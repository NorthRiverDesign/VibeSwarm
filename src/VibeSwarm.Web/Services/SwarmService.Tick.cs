using Microsoft.EntityFrameworkCore;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Services;

namespace VibeSwarm.Web.Services;

public sealed partial class SwarmService
{
	private static readonly TimeSpan ResetMargin = TimeSpan.FromMinutes(1);

	/// <summary>One step of a swarm: take stock of its agents, then start more where it can.</summary>
	internal async Task TickAsync(Guid runId, CancellationToken cancellationToken)
	{
		await Gate.WaitAsync(cancellationToken);
		try
		{
			var run = await LoadRunAsync(runId, cancellationToken);
			if (run == null || !run.IsActive)
			{
				return;
			}

			await SyncAgentsAsync(run, cancellationToken);
			switch (run.Status)
			{
				case SwarmRunStatus.Running:
					await AdvanceAsync(run, cancellationToken);
					break;
				case SwarmRunStatus.Stopping:
					FinishIfIdle(run, SwarmRunStatus.Stopped);
					break;
			}

			await _db.SaveChangesAsync(cancellationToken);
			if (!run.IsActive)
			{
				_logger.LogInformation("Swarm {RunId} finished ({Status}): {Reason}", run.Id, run.Status, run.StopReason);
				if (!IsOwnerStop(run.StopReason))
				{
					await NotifyFinishedAsync(run, cancellationToken);
				}
			}
		}
		finally
		{
			Gate.Release();
		}
	}

	/// <summary>
	/// Records how each finished agent's job ended and refreshes the swarm's totals: agents, results,
	/// failures in a row and what their runs used.
	/// </summary>
	private async Task SyncAgentsAsync(SwarmRun run, CancellationToken cancellationToken)
	{
		await AdoptUntrackedAgentsAsync(run, cancellationToken);
		var memberJobIds = run.Agents.Where(a => a.JobId.HasValue).Select(a => a.JobId!.Value).ToList();
		var merges = await LoadMergeJobsAsync(run, memberJobIds, cancellationToken);
		foreach (var agent in run.Agents)
		{
			if (agent.JobId is Guid id && merges.TryGetValue(id, out var merge))
			{
				agent.MergeJobId = merge.Id;
				agent.MergeJobStatus = merge.Status;
			}
		}

		var working = run.Agents.Where(a => a.Outcome == SwarmAgentOutcome.Working).ToList();
		if (working.Count > 0)
		{
			var jobIds = working.Where(a => a.JobId.HasValue).Select(a => a.JobId!.Value).ToList();
			var jobs = await _db.Jobs.AsNoTracking()
				.Where(j => jobIds.Contains(j.Id))
				.Select(j => new { j.Id, j.Status, j.BuildVerified, j.ChangedFilesCount, j.ErrorMessage, j.CompletedAt, j.ProviderId, j.SessionSummary })
				.ToDictionaryAsync(j => j.Id, cancellationToken);
			var heldProviders = new Dictionary<Guid, bool>();
			var loggedOverlaps = merges.Count == 0
				? []
				: (await _db.SwarmRunEvents.AsNoTracking()
					.Where(e => e.SwarmRunId == run.Id && e.Kind == SwarmEventKind.Overlapped && e.JobId != null)
					.Select(e => e.JobId!.Value)
					.ToListAsync(cancellationToken)).ToHashSet();

			foreach (var agent in working)
			{
				if (agent.JobId is not Guid jobId || !jobs.TryGetValue(jobId, out var job))
				{
					// The job was deleted: nothing more will come of it.
					agent.Outcome = SwarmAgentOutcome.Interrupted;
					agent.FinishedAt = DateTime.UtcNow;
					LogEvent(run, SwarmEventKind.Interrupted, agent.Title, agent.ProjectId, agent.JobId, "Its job was deleted.");
					continue;
				}

				if (!FinishedJobStatuses.Contains(job.Status))
				{
					continue;
				}

				string? reason;
				if (job.Status == JobStatus.Completed && merges.TryGetValue(jobId, out var merge))
				{
					// Its work overlapped work that landed first and waits on its branch for a merge
					// job: the agent's part in the swarm ends when that merge does, and as it does.
					if (loggedOverlaps.Add(merge.Id))
					{
						LogEvent(run, SwarmEventKind.Overlapped, agent.Title, agent.ProjectId, merge.Id,
							"Its changes overlap work another agent landed first, so a merge job is combining the two.");
					}

					if (!FinishedJobStatuses.Contains(merge.Status))
					{
						continue;
					}

					agent.Outcome = ClassifyMergeOutcome(merge.Status, merge.BuildVerified);
					agent.FinishedAt = merge.CompletedAt ?? DateTime.UtcNow;
					reason = agent.Outcome switch
					{
						SwarmAgentOutcome.Succeeded => "Merged in after overlapping another agent's work.",
						SwarmAgentOutcome.Failed => "Its merge failed, so its work is still on its own branch.",
						_ => "Its merge was cancelled, so its work is still on its own branch."
					};
				}
				else
				{
					var usageLimited = false;
					if (job.Status == JobStatus.Failed && !ProviderFailureClassifier.IsNoChangeRun(job.ErrorMessage))
					{
						if (!heldProviders.TryGetValue(job.ProviderId, out usageLimited))
						{
							usageLimited = await GetUsageHoldAsync(job.ProviderId, null, cancellationToken) != null;
							heldProviders[job.ProviderId] = usageLimited;
						}
					}

					agent.Outcome = ClassifyOutcome(job.Status, job.BuildVerified, job.ChangedFilesCount, job.ErrorMessage, usageLimited);
					agent.FinishedAt = job.CompletedAt ?? DateTime.UtcNow;
					reason = agent.Outcome switch
					{
						SwarmAgentOutcome.Failed when job.Status == JobStatus.Completed => "Its build or tests failed, so its work wasn't added.",
						SwarmAgentOutcome.Interrupted when usageLimited => "Cut short by a usage limit.",
						SwarmAgentOutcome.Interrupted => "Cancelled.",
						SwarmAgentOutcome.NoChange => "Nothing needed changing.",
						_ => FirstLine(job.ErrorMessage)
					};
				}

				if (job.Status == JobStatus.Cancelled && agent.IdeaId is Guid ideaId)
				{
					// An agent cancelled mid-run can leave its idea tied to the dead job; release it
					// so the idea is back in the backlog, as stopping a swarm promises.
					await _db.Ideas.IgnoreQueryFilters()
						.Where(i => i.Id == ideaId && i.JobId == jobId)
						.ExecuteUpdateAsync(setters => setters
							.SetProperty(i => i.JobId, (Guid?)null)
							.SetProperty(i => i.IsProcessing, false), cancellationToken);
				}
				if (agent.Outcome == SwarmAgentOutcome.Succeeded && !agent.IsPolish
					&& run.Projects.FirstOrDefault(rp => rp.ProjectId == agent.ProjectId) is { } project)
				{
					project.ChangesSincePolish++;
				}

				var landedAs = agent.Outcome == SwarmAgentOutcome.Succeeded && !string.IsNullOrWhiteSpace(job.SessionSummary)
					? FirstLine(job.SessionSummary)
					: null;
				var kind = agent.Outcome switch
				{
					SwarmAgentOutcome.Succeeded => SwarmEventKind.Landed,
					SwarmAgentOutcome.Failed => SwarmEventKind.Failed,
					SwarmAgentOutcome.NoChange => SwarmEventKind.NoChange,
					_ => SwarmEventKind.Interrupted
				};
				LogEvent(run, kind, landedAs ?? agent.Title, agent.ProjectId, jobId, reason);
			}
		}

		run.AgentsStarted = run.Agents.Count;
		run.AgentsSucceeded = run.Agents.Count(a => a.Outcome == SwarmAgentOutcome.Succeeded);
		run.AgentsFailed = run.Agents.Count(a => a.Outcome == SwarmAgentOutcome.Failed);
		run.ConsecutiveFailures = CountTrailingFailures(run.Agents);
		await RefreshConsumptionAsync(run, merges.Values.Select(m => m.Id), cancellationToken);
	}

	/// <summary>A merge that finished cleanly landed the agent's work; anything else left it on its branch.</summary>
	internal static SwarmAgentOutcome ClassifyMergeOutcome(JobStatus status, bool? buildVerified) => status switch
	{
		JobStatus.Completed when buildVerified != false => SwarmAgentOutcome.Succeeded,
		JobStatus.Cancelled => SwarmAgentOutcome.Interrupted,
		_ => SwarmAgentOutcome.Failed
	};

	/// <summary>
	/// Takes in jobs that carry one of the swarm's group ids but have no agent row, as when the
	/// service stopped between creating an agent's job and saving its row.
	/// </summary>
	private async Task AdoptUntrackedAgentsAsync(SwarmRun run, CancellationToken cancellationToken)
	{
		var groups = run.Projects.Select(rp => (Guid?)rp.AgentGroupId).ToList();
		var known = run.Agents.Where(a => a.JobId.HasValue).Select(a => a.JobId!.Value).ToList();
		var untracked = await _db.Jobs.AsNoTracking()
			.Where(j => groups.Contains(j.SwarmId) && !known.Contains(j.Id) && j.MergeFromBranch == null)
			.Select(j => new { j.Id, j.ProjectId, j.Title, j.Tags, j.CreatedAt })
			.ToListAsync(cancellationToken);
		foreach (var job in untracked)
		{
			var ideaId = await _db.Ideas.AsNoTracking().Where(i => i.JobId == job.Id).Select(i => (Guid?)i.Id).FirstOrDefaultAsync(cancellationToken);
			var agent = new SwarmRunAgent
			{
				SwarmRunId = run.Id,
				ProjectId = job.ProjectId,
				JobId = job.Id,
				IdeaId = ideaId,
				IsPolish = job.Tags?.Contains(SwarmPrompts.PolishJobTag, StringComparison.Ordinal) == true,
				Title = Truncate(AutoPilotPrompts.Shorten(job.Title), SwarmLimits.TitleMaxLength),
				StartedAt = job.CreatedAt
			};
			TrackAgent(run, agent);
			_logger.LogInformation("Swarm {RunId} adopted job {JobId}, which had no agent row", run.Id, job.Id);
		}
	}

	/// <summary>
	/// Adds an agent row. EF already puts a new row into its tracked run's collection, so it is
	/// added there only when it isn't, or the swarm would count it twice until the next tick.
	/// </summary>
	private void TrackAgent(SwarmRun run, SwarmRunAgent agent)
	{
		_db.SwarmRunAgents.Add(agent);
		if (!run.Agents.Contains(agent))
		{
			run.Agents.Add(agent);
		}
	}

	internal static SwarmAgentOutcome ClassifyOutcome(JobStatus status, bool? buildVerified, int? changedFiles, string? errorMessage, bool usageLimited) => status switch
	{
		JobStatus.Completed when buildVerified == false => SwarmAgentOutcome.Failed,
		JobStatus.Completed when changedFiles == 0 => SwarmAgentOutcome.NoChange,
		JobStatus.Completed => SwarmAgentOutcome.Succeeded,
		JobStatus.Failed when ProviderFailureClassifier.IsNoChangeRun(errorMessage) => SwarmAgentOutcome.NoChange,
		// A run cut short by a usage limit says nothing about the idea, so it isn't held against the swarm.
		JobStatus.Failed when usageLimited => SwarmAgentOutcome.Interrupted,
		JobStatus.Failed => SwarmAgentOutcome.Failed,
		_ => SwarmAgentOutcome.Interrupted
	};

	/// <summary>Failures since the last agent that landed something, in the order agents finished.</summary>
	internal static int CountTrailingFailures(IEnumerable<SwarmRunAgent> agents)
	{
		var count = 0;
		foreach (var agent in agents
			.Where(a => a.Outcome is SwarmAgentOutcome.Succeeded or SwarmAgentOutcome.Failed && a.FinishedAt.HasValue)
			.OrderByDescending(a => a.FinishedAt))
		{
			if (agent.Outcome != SwarmAgentOutcome.Failed)
			{
				break;
			}

			count++;
		}

		return count;
	}

	/// <param name="mergeJobIds">The jobs merging agents' overlapping work in, which the run pays for too.</param>
	private async Task RefreshConsumptionAsync(SwarmRun run, IEnumerable<Guid> mergeJobIds, CancellationToken cancellationToken)
	{
		var jobIds = run.Agents.Where(a => a.JobId.HasValue).Select(a => a.JobId!.Value).Concat(mergeJobIds).Distinct().ToList();
		if (jobIds.Count == 0)
		{
			return;
		}

		var records = await _db.ProviderUsageRecords.AsNoTracking()
			.Where(r => r.JobId != null && jobIds.Contains(r.JobId.Value))
			.Select(r => new { r.InputTokens, r.OutputTokens, r.CostUsd, r.PremiumRequestsConsumed })
			.ToListAsync(cancellationToken);
		run.InputTokens = records.Sum(r => (long)(r.InputTokens ?? 0));
		run.OutputTokens = records.Sum(r => (long)(r.OutputTokens ?? 0));
		run.CostUsd = records.Sum(r => r.CostUsd ?? 0m);
		run.PremiumRequests = records.Sum(r => r.PremiumRequestsConsumed ?? 0);
	}

	/// <summary>Starts what the swarm has room for, and finishes it once there is nothing left to do.</summary>
	private async Task AdvanceAsync(SwarmRun run, CancellationToken cancellationToken)
	{
		if (run.ConsecutiveFailures >= run.MaxConsecutiveFailures)
		{
			await StopCoreAsync(run,
				$"{run.ConsecutiveFailures} agents failed in a row, so the swarm stopped to save usage. Look at their jobs, then start it again.",
				cancelWorking: false,
				cancellationToken);
			return;
		}

		var now = DateTime.UtcNow;
		var budgetLeft = run.MaxAgents - run.AgentsStarted;
		var projectIds = run.Projects.Select(rp => rp.ProjectId).ToList();
		var projects = await _db.Projects.AsNoTracking()
			.Where(p => projectIds.Contains(p.Id))
			.Select(p => new { p.Id, p.Name, p.IdeasProcessingActive, p.LeadProviderId })
			.ToDictionaryAsync(p => p.Id, cancellationToken);
		var autoPilot = await GetAutoPilotProjectIdsAsync(cancellationToken);
		// The run's own jobs, merges of its agents' overlapping work included, aren't "other" jobs.
		var memberJobIds = run.Agents.Where(a => a.JobId.HasValue).Select(a => a.JobId!.Value)
			.Concat(run.Agents.Where(a => a.MergeJobId.HasValue).Select(a => a.MergeJobId!.Value))
			.ToList();
		var otherJobs = await _db.Jobs.AsNoTracking()
			.Where(j => projectIds.Contains(j.ProjectId) && OccupyingJobStatuses.Contains(j.Status) && !memberJobIds.Contains(j.Id))
			.GroupBy(j => j.ProjectId)
			.Select(g => new { ProjectId = g.Key, Count = g.Count() })
			.ToDictionaryAsync(g => g.ProjectId, g => g.Count, cancellationToken);
		var attemptedIdeas = run.Agents.Where(a => a.IdeaId.HasValue).Select(a => a.IdeaId!.Value).ToHashSet();
		var holds = new Dictionary<Guid, (DateTime Until, string Reason)?>();
		string? holdMessage = null;

		// Something keeps a project from starting agents: say so, and log it once when it begins.
		void Hold(SwarmRunProject rp, string note)
		{
			if (!IsSameHold(rp.Note, note))
			{
				LogEvent(run, SwarmEventKind.Waiting, note, rp.ProjectId);
			}

			rp.Note = note;
		}

		// The projects with the fewest agents so far go first, so a small budget is shared out.
		foreach (var rp in run.Projects.OrderBy(rp => run.Agents.Count(a => a.ProjectId == rp.ProjectId)).ThenBy(rp => rp.Id))
		{
			var working = run.Agents.Count(a => a.ProjectId == rp.ProjectId && a.Outcome == SwarmAgentOutcome.Working);
			if (!projects.TryGetValue(rp.ProjectId, out var project))
			{
				rp.IsDone = true;
				rp.Note = "The project was removed.";
				continue;
			}

			if (autoPilot.Contains(rp.ProjectId))
			{
				Hold(rp, "Waiting: auto-pilot is running here.");
				continue;
			}

			if (project.IdeasProcessingActive)
			{
				Hold(rp, "Waiting: this project is working through its ideas one at a time.");
				continue;
			}

			if (otherJobs.GetValueOrDefault(rp.ProjectId) > 0)
			{
				// Other jobs (a schedule, yours) can't start while swarm agents hold the checkout, so
				// the swarm lets them go first.
				Hold(rp, "Letting other jobs here finish first.");
				continue;
			}

			if (run.Agents.Any(a => a.ProjectId == rp.ProjectId && a.Outcome == SwarmAgentOutcome.Working && a.MergeJobId.HasValue))
			{
				// A merge needs the checkout to itself; new agents would only keep it waiting.
				Hold(rp, "Merging an agent's overlapping work before starting more.");
				continue;
			}

			if (_planning.IsPlanning(rp.Id))
			{
				rp.Note = "Planning the next changes...";
			}

			var executor = await ResolveExecutorAsync(rp.ProjectId, run.ProfileId, cancellationToken);
			if (executor == null)
			{
				Hold(rp, "No enabled provider can run this project's jobs.");
				continue;
			}

			if (!holds.TryGetValue(executor.Value.ProviderId, out var hold))
			{
				hold = await GetUsageHoldAsync(executor.Value.ProviderId, run.UsageCeilingPercent, cancellationToken);
				holds[executor.Value.ProviderId] = hold;
			}

			if (hold != null)
			{
				Hold(rp, $"Holding new agents: {hold.Value.Reason}.");
				holdMessage ??= rp.Note;
				continue;
			}

			var polishWorking = run.Agents.Any(a => a.ProjectId == rp.ProjectId && a.IsPolish && a.Outcome == SwarmAgentOutcome.Working);
			if (polishWorking)
			{
				rp.Note = "Polishing the latest changes before starting more.";
				continue;
			}

			if (run.PolishEvery > 0 && rp.ChangesSincePolish >= run.PolishEvery)
			{
				if (working > 0)
				{
					rp.Note = "Polishing once the agents working here finish.";
					continue;
				}

				if (budgetLeft <= 0)
				{
					continue;
				}

				await StartPolishAgentAsync(run, rp, cancellationToken);
				budgetLeft--;
				continue;
			}

			var slots = Math.Min(run.AgentsPerProject - working, budgetLeft);
			var readyIdeas = await _db.Ideas.AsNoTracking()
				.Where(i => i.ProjectId == rp.ProjectId && i.JobId == null && !i.IsProcessing)
				.OrderBy(i => i.SortOrder)
				.ThenBy(i => i.CreatedAt)
				.Select(i => new { i.Id, i.Description })
				.ToListAsync(cancellationToken);
			var fresh = readyIdeas.Where(i => !attemptedIdeas.Contains(i.Id)).ToList();
			if (fresh.Count > 0)
			{
				rp.IsDone = false;
			}

			var started = 0;
			var batch = fresh.Take(Math.Max(0, slots)).ToList();
			foreach (var idea in batch)
			{
				// Agents started before this one are tracked by now; the ones after it in the batch
				// aren't yet, so they are named here, and every agent of the batch knows the others.
				var startingAfter = batch.Skip(started + 1).Select(i => AutoPilotPrompts.Shorten(i.Description)).ToList();
				await StartIdeaAgentAsync(run, rp, idea.Id, idea.Description, startingAfter, cancellationToken);
				attemptedIdeas.Add(idea.Id);
				started++;
				budgetLeft--;
			}

			if (started > 0)
			{
				rp.Note = null;
				continue;
			}

			if (fresh.Count > 0)
			{
				// Full for now: ideas wait for a free slot or more budget.
				if (!_planning.IsPlanning(rp.Id))
				{
					rp.Note = null;
				}

				continue;
			}

			if (budgetLeft > 0 && working < run.AgentsPerProject)
			{
				await RefillAsync(run, rp, project.LeadProviderId.HasValue, working, Math.Min(run.AgentsPerProject, budgetLeft), executor.Value, now, cancellationToken);
			}
		}

		if (budgetLeft <= 0)
		{
			run.StatusMessage = run.AgentsWorking > 0
				? $"Used its budget of {run.MaxAgents} agents. Finishing the ones still working."
				: null;
			run.StopReason ??= $"Used its budget of {run.MaxAgents} agents.";
			FinishIfIdle(run, SwarmRunStatus.Completed);
			return;
		}

		run.StatusMessage = holdMessage != null && run.AgentsWorking == 0
			? holdMessage
			: null;

		if (run.Projects.All(rp => rp.IsDone))
		{
			run.StopReason ??= DescribeFinish(run);
			FinishIfIdle(run, SwarmRunStatus.Completed);
		}
	}

	/// <summary>Why a swarm whose projects are all done finished: planning kept failing, the goal looks met, or the work ran out.</summary>
	internal static string DescribeFinish(SwarmRun run)
	{
		var failed = run.Projects.FirstOrDefault(rp => rp.PlanFailures >= SwarmLimits.MaxPlanFailures);
		if (failed != null)
		{
			return Truncate($"Planning kept failing, so the swarm stopped. {failed.Note}", SwarmLimits.MessageMaxLength);
		}

		// Planning, not the refill setting, decides: a project with no Lead plans with its provider too.
		var plannedOut = run.Projects.Any(rp => rp.PlanMisses >= SwarmLimits.MaxPlanMisses);
		if (plannedOut && !string.IsNullOrWhiteSpace(run.Goal))
		{
			return "The goal looks met: planning found nothing left to do for it.";
		}

		// Finishing without one agent is a surprise, so say why while the projects' notes still hold it.
		var note = run.AgentsStarted == 0
			? run.Projects.Select(rp => rp.Note).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n))
			: null;
		return note != null
			? Truncate($"Finished without starting an agent. {note}", SwarmLimits.MessageMaxLength)
			: "Ran out of work: every project's backlog is done.";
	}

	/// <summary>A project's backlog ran dry: plan more, ask the Lead, or call it done.</summary>
	/// <param name="batchSize">How many changes to plan: one per agent the project runs at once, never more than the budget has left.</param>
	private async Task RefillAsync(SwarmRun run, SwarmRunProject rp, bool hasLead, int working, int batchSize, (Guid ProviderId, string? ModelId) executor, DateTime now, CancellationToken cancellationToken)
	{
		switch (run.Refill)
		{
			case SwarmRefillMode.ProviderPlans:
				await PlanMoreAsync(run, rp, working, batchSize, executor, now, cancellationToken);
				return;

			case SwarmRefillMode.LeadSuggests:
				// With no Lead to ask, or once asking it failed, the project's coding provider plans
				// toward the goal instead, so the swarm doesn't end before it starts.
				if (!hasLead || _lead == null || rp.LastPlannedAt != null || _planning.IsPlanning(rp.Id))
				{
					await PlanMoreAsync(run, rp, working, batchSize, executor, now, cancellationToken);
					if (!hasLead && _planning.IsPlanning(rp.Id))
					{
						rp.Note = "No Lead here, so its coding provider is planning the next changes...";
					}

					return;
				}

				if (rp.LeadAskedAt == null)
				{
					var asked = await _lead.TryStartReviewForSwarmAsync(rp.ProjectId, cancellationToken);
					rp.LeadAskedAt = now;
					LogEvent(run, SwarmEventKind.LeadAsked, asked
						? "Asked the Lead for more ideas. They wait for your approval before agents take them."
						: "Couldn't ask the Lead, so the coding provider plans the next changes instead.", rp.ProjectId);
					if (!asked)
					{
						await PlanMoreAsync(run, rp, working, batchSize, executor, now, cancellationToken);
						if (_planning.IsPlanning(rp.Id))
						{
							rp.Note = "Couldn't ask the Lead, so the coding provider is planning the next changes...";
						}

						return;
					}

					rp.Note = "Asked the Lead for more ideas.";
					return;
				}

				var reviewRunning = await _db.LeadReviews.AsNoTracking()
					.AnyAsync(r => r.ProjectId == rp.ProjectId && r.Status == LeadReviewStatus.Running, cancellationToken);
				if (reviewRunning)
				{
					rp.Note = "The Lead is looking for more ideas...";
					return;
				}

				var waiting = await _db.Ideas.IgnoreQueryFilters().AsNoTracking()
					.CountAsync(i => i.ProjectId == rp.ProjectId && i.NeedsApproval && i.DismissedAt == null, cancellationToken);
				if (waiting > 0)
				{
					rp.Note = $"{waiting} suggestion{(waiting == 1 ? "" : "s")} from the Lead wait for your approval.";
					return;
				}

				if (working == 0)
				{
					rp.IsDone = true;
					rp.Note = "Backlog done, and the Lead found nothing more.";
				}

				return;

			default:
				if (working == 0)
				{
					rp.IsDone = true;
					rp.Note = "Backlog done.";
				}

				return;
		}
	}

	/// <summary>Has the project's coding provider plan the next changes, or calls the project done once planning finds nothing more.</summary>
	private async Task PlanMoreAsync(SwarmRun run, SwarmRunProject rp, int working, int batchSize, (Guid ProviderId, string? ModelId) executor, DateTime now, CancellationToken cancellationToken)
	{
		if (_planning.IsPlanning(rp.Id))
		{
			rp.Note = "Planning the next changes...";
			return;
		}

		if (rp.PlanMisses >= SwarmLimits.MaxPlanMisses)
		{
			if (working == 0)
			{
				rp.IsDone = true;
				rp.Note = string.IsNullOrWhiteSpace(run.Goal)
					? "Planning found nothing new to do here."
					: "The goal looks met here: planning found nothing left to do for it.";
			}

			return;
		}

		if (rp.PlanFailures >= SwarmLimits.MaxPlanFailures)
		{
			if (working == 0)
			{
				// The note already holds the provider's error.
				rp.IsDone = true;
			}

			return;
		}

		if ((rp.PlanMisses > 0 || rp.PlanFailures > 0) && rp.LastPlannedAt is DateTime last && now - last < PlanRetryDelay)
		{
			return;
		}

		await StartPlanningAsync(run, rp, batchSize, executor, cancellationToken);
	}

	/// <param name="startingWith">Ideas of the same batch whose agents start right after this one.</param>
	private async Task StartIdeaAgentAsync(SwarmRun run, SwarmRunProject rp, Guid ideaId, string description, IReadOnlyList<string> startingWith, CancellationToken cancellationToken)
	{
		var agent = new SwarmRunAgent
		{
			SwarmRunId = run.Id,
			ProjectId = rp.ProjectId,
			IdeaId = ideaId,
			Title = Truncate(AutoPilotPrompts.Shorten(description), SwarmLimits.TitleMaxLength)
		};

		try
		{
			// Agents of a swarm always share its group id, even one at a time: each works in a worktree
			// and commits, so the next one builds on its work whatever the project's commit setting.
			// Each is told the goal and what its teammates are doing, so they work as a team.
			var job = await _ideas.ConvertToJobAsync(ideaId, new IdeaProcessingOptions
			{
				ProfileId = run.ProfileId,
				SwarmId = rp.AgentGroupId,
				PromptAppendix = BuildAgentBrief(run, rp.ProjectId, startingWith)
			}, cancellationToken);
			agent.JobId = job?.Id;
			if (job == null)
			{
				agent.Outcome = SwarmAgentOutcome.Interrupted;
				agent.FinishedAt = DateTime.UtcNow;
				rp.Note = "Couldn't start an agent for an idea; it was skipped.";
			}
			else
			{
				LogEvent(run, SwarmEventKind.AgentStarted, agent.Title, rp.ProjectId, job.Id);
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			_logger.LogWarning(ex, "Swarm {RunId} couldn't start an agent for idea {IdeaId}", run.Id, ideaId);
			agent.Outcome = SwarmAgentOutcome.Interrupted;
			agent.FinishedAt = DateTime.UtcNow;
			rp.Note = Truncate($"Couldn't start an agent: {ex.Message}", SwarmLimits.MessageMaxLength);
		}

		TrackAgent(run, agent);
		run.AgentsStarted = run.Agents.Count;
	}

	private async Task StartPolishAgentAsync(SwarmRun run, SwarmRunProject rp, CancellationToken cancellationToken)
	{
		var landed = run.Agents
			.Where(a => a.ProjectId == rp.ProjectId && a.Outcome == SwarmAgentOutcome.Succeeded && !a.IsPolish)
			.OrderByDescending(a => a.FinishedAt)
			.Take(rp.ChangesSincePolish)
			.ToList();
		var count = rp.ChangesSincePolish;
		rp.ChangesSincePolish = 0;
		var agent = new SwarmRunAgent
		{
			SwarmRunId = run.Id,
			ProjectId = rp.ProjectId,
			IsPolish = true,
			Title = SwarmPrompts.BuildPolishTitle(count)
		};

		try
		{
			var lastJobId = landed.FirstOrDefault()?.JobId;
			var branch = lastJobId.HasValue
				? await _db.Jobs.AsNoTracking().Where(j => j.Id == lastJobId.Value).Select(j => j.Branch).FirstOrDefaultAsync(cancellationToken)
				: null;
			var job = await _jobs.CreateAsync(new Job
			{
				ProjectId = rp.ProjectId,
				ProfileId = run.ProfileId,
				ProviderId = Guid.Empty,
				Branch = branch,
				Title = agent.Title,
				GoalPrompt = SwarmPrompts.BuildPolishGoal(landed.Select(a => a.Title).ToList(), run.Goal),
				Tags = SwarmPrompts.PolishJobTag,
				SwarmId = rp.AgentGroupId,
				Status = JobStatus.New
			}, cancellationToken);
			agent.JobId = job.Id;
			rp.Note = "Polishing the latest changes before starting more.";
			LogEvent(run, SwarmEventKind.PolishStarted, agent.Title, rp.ProjectId, job.Id,
				string.Join(Environment.NewLine, landed.Select(a => $"- {a.Title}")));
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			_logger.LogWarning(ex, "Swarm {RunId} couldn't start a polish pass for project {ProjectId}", run.Id, rp.ProjectId);
			agent.Outcome = SwarmAgentOutcome.Interrupted;
			agent.FinishedAt = DateTime.UtcNow;
			rp.Note = Truncate($"Couldn't start a polish pass: {ex.Message}", SwarmLimits.MessageMaxLength);
		}

		TrackAgent(run, agent);
		run.AgentsStarted = run.Agents.Count;
	}

	/// <summary>
	/// Asks the project's coding provider for the next batch of changes, in the background so other
	/// projects keep starting agents meanwhile. Its ideas join the backlog without waiting for approval.
	/// </summary>
	private async Task StartPlanningAsync(SwarmRun run, SwarmRunProject rp, int batchSize, (Guid ProviderId, string? ModelId) executor, CancellationToken cancellationToken)
	{
		// A round that finished while this tick ran has written its result after the tick read
		// the project; never plan again on that stale picture.
		var lastPlanned = await _db.SwarmRunProjects.AsNoTracking()
			.Where(p => p.Id == rp.Id)
			.Select(p => p.LastPlannedAt)
			.FirstOrDefaultAsync(cancellationToken);
		if (lastPlanned != rp.LastPlannedAt)
		{
			return;
		}

		var recentWork = await GetRecentWorkAsync(rp.ProjectId, cancellationToken);
		var inFlight = run.Agents
			.Where(a => a.ProjectId == rp.ProjectId && a.Outcome == SwarmAgentOutcome.Working && !a.IsPolish)
			.Select(a => a.Title)
			.ToList();
		// No more ideas than there is room for, so the swarm doesn't plan work it then leaves unbuilt.
		var ideaCount = Math.Clamp(batchSize, SuggestIdeasRequest.MinIdeaCount, SuggestIdeasRequest.MaxIdeaCount);
		var request = new SuggestIdeasRequest
		{
			UseInference = false,
			ProviderId = executor.ProviderId,
			ModelId = executor.ModelId,
			IdeaCount = ideaCount,
			Focus = string.IsNullOrWhiteSpace(run.Goal) ? null : Truncate(run.Goal, Shared.Validation.ValidationLimits.IdeaSuggestionFocusMaxLength),
			AdditionalContext = SwarmPrompts.BuildPlanningContext(run.Goal, rp.PlanningRounds, run.AgentsPerProject, recentWork, inFlight)
		};
		var runId = run.Id;
		var projectId = rp.ProjectId;
		var runProjectId = rp.Id;
		var hasGoal = !string.IsNullOrWhiteSpace(run.Goal);

		var started = _planning.TryStart(run.Id, runProjectId, async (services, token) =>
		{
			var ideas = services.GetRequiredService<IIdeaService>();
			var db = services.GetRequiredService<VibeSwarmDbContext>();
			PlanningOutcome outcome;
			string? note;
			IReadOnlyList<string> planned = [];
			try
			{
				var result = await ideas.SuggestIdeasFromCodebaseAsync(projectId, request, token);
				outcome = ClassifyPlanning(result);
				planned = result.Ideas.Select(i => AutoPilotPrompts.Shorten(i.Description)).ToList();
				note = outcome switch
				{
					PlanningOutcome.Found => null,
					PlanningOutcome.NothingNew => hasGoal ? "Planning found nothing more to do for the goal." : "Planning found nothing new.",
					_ => Truncate($"Planning failed: {result.Message}", SwarmLimits.MessageMaxLength)
				};
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested)
			{
				return;
			}
			catch (Exception ex)
			{
				outcome = PlanningOutcome.Failed;
				note = Truncate($"Planning failed: {ex.Message}", SwarmLimits.MessageMaxLength);
			}

			var at = DateTime.UtcNow;
			var row = db.SwarmRunProjects.Where(p => p.Id == runProjectId);
			switch (outcome)
			{
				case PlanningOutcome.Found:
					await row.ExecuteUpdateAsync(setters => setters
						.SetProperty(p => p.PlanningRounds, p => p.PlanningRounds + 1)
						.SetProperty(p => p.PlanMisses, 0)
						.SetProperty(p => p.PlanFailures, 0)
						.SetProperty(p => p.LastPlannedAt, at)
						.SetProperty(p => p.Note, (string?)null), CancellationToken.None);
					break;
				case PlanningOutcome.NothingNew:
					await row.ExecuteUpdateAsync(setters => setters
						.SetProperty(p => p.PlanningRounds, p => p.PlanningRounds + 1)
						.SetProperty(p => p.PlanMisses, p => p.PlanMisses + 1)
						.SetProperty(p => p.PlanFailures, 0)
						.SetProperty(p => p.LastPlannedAt, at)
						.SetProperty(p => p.Note, note), CancellationToken.None);
					break;
				default:
					// A failure says nothing about the goal, so it isn't a miss: back off and try again.
					await row.ExecuteUpdateAsync(setters => setters
						.SetProperty(p => p.PlanFailures, p => p.PlanFailures + 1)
						.SetProperty(p => p.LastPlannedAt, at)
						.SetProperty(p => p.Note, note), CancellationToken.None);
					break;
			}

			try
			{
				db.SwarmRunEvents.Add(outcome switch
				{
					PlanningOutcome.Found => NewEvent(runId, SwarmEventKind.Planned,
						$"{planned.Count} change{(planned.Count == 1 ? "" : "s")}{(hasGoal ? " toward the goal" : "")}.", projectId, null,
						string.Join(Environment.NewLine, planned.Select(title => $"- {title}"))),
					PlanningOutcome.NothingNew => NewEvent(runId, SwarmEventKind.PlannedNothing, note ?? "Planning found nothing new.", projectId),
					_ => NewEvent(runId, SwarmEventKind.PlanFailed, note ?? "Planning failed.", projectId)
				});
				await db.SaveChangesAsync(CancellationToken.None);
			}
			catch (Exception ex)
			{
				// The log is a record, not a control: planning's result is already saved.
				services.GetService<ILogger<SwarmService>>()?.LogDebug(ex, "Couldn't log a planning round of swarm {RunId}", runId);
			}
		});

		rp.Note = started ? "Planning the next changes..." : rp.Note;
		if (started)
		{
			LogEvent(run, SwarmEventKind.Planning,
				$"Asked the coding provider for the next {ideaCount} change{(ideaCount == 1 ? "" : "s")}" +
				(inFlight.Count > 0 ? $", clear of the {inFlight.Count} being built now." : "."),
				rp.ProjectId);
			_logger.LogInformation("Swarm {RunId} is planning more work for project {ProjectId}", run.Id, rp.ProjectId);
		}
	}

	internal enum PlanningOutcome
	{
		Found,
		NothingNew,
		Failed
	}

	/// <summary>
	/// New ideas, an answer with none (the planner found nothing left, which with a goal means it
	/// looks met), or a failure that says nothing either way.
	/// </summary>
	internal static PlanningOutcome ClassifyPlanning(SuggestIdeasResult result) =>
		result.Success && result.Ideas.Count > 0 ? PlanningOutcome.Found
		: result.Success || result.Stage == SuggestIdeasStage.ParseFailed ? PlanningOutcome.NothingNew
		: PlanningOutcome.Failed;

	/// <summary>The project's recent jobs, so planning doesn't suggest them again.</summary>
	private async Task<List<AutoPilotWorkItem>> GetRecentWorkAsync(Guid projectId, CancellationToken cancellationToken)
	{
		var jobs = await _db.Jobs.AsNoTracking()
			.Where(j => j.ProjectId == projectId && j.Title != null && FinishedJobStatuses.Contains(j.Status))
			.OrderByDescending(j => j.CreatedAt)
			.Take(RecentWorkCount)
			.Select(j => new { j.Title, j.Status, j.ErrorMessage, j.ChangedFilesCount, j.Tags })
			.ToListAsync(cancellationToken);

		return jobs
			.Where(j => j.Tags == null || (!j.Tags.Contains(SwarmPrompts.PolishJobTag) && !j.Tags.Contains(AutoPilotPrompts.PolishJobTag)))
			.Select(j => new AutoPilotWorkItem(
				j.Title!,
				j.Status == JobStatus.Completed,
				(j.Status == JobStatus.Completed && j.ChangedFilesCount == 0)
					|| (j.Status == JobStatus.Failed && ProviderFailureClassifier.IsNoChangeRun(j.ErrorMessage))))
			.ToList();
	}

	/// <summary>
	/// The provider (and model) the project's agents run on: the swarm's profile, else the project's
	/// first enabled build provider, else the default provider. Usage is checked and planning done there.
	/// </summary>
	private async Task<(Guid ProviderId, string? ModelId)?> ResolveExecutorAsync(Guid projectId, Guid? profileId, CancellationToken cancellationToken)
	{
		if (profileId is Guid id)
		{
			var profile = await _db.Profiles.AsNoTracking()
				.Where(p => p.Id == id && p.ProviderId != null && p.Provider != null && p.Provider.IsEnabled)
				.Select(p => new { p.ProviderId, p.ModelId })
				.FirstOrDefaultAsync(cancellationToken);
			if (profile != null)
			{
				return (profile.ProviderId!.Value, profile.ModelId);
			}
		}

		var entry = await _db.ProjectProviders.AsNoTracking()
			.Where(e => e.ProjectId == projectId && e.IsEnabled && _db.Providers.Any(p => p.Id == e.ProviderId && p.IsEnabled))
			.OrderBy(e => e.Priority)
			.Select(e => new { e.ProviderId, e.ProfileId })
			.FirstOrDefaultAsync(cancellationToken);
		if (entry != null)
		{
			var model = entry.ProfileId is Guid entryProfileId
				? await _db.Profiles.AsNoTracking().Where(p => p.Id == entryProfileId).Select(p => p.ModelId).FirstOrDefaultAsync(cancellationToken)
				: null;
			return (entry.ProviderId, model);
		}

		var fallback = await _db.Providers.AsNoTracking()
			.Where(p => p.IsEnabled)
			.OrderByDescending(p => p.IsDefault)
			.ThenBy(p => p.Name)
			.Select(p => (Guid?)p.Id)
			.FirstOrDefaultAsync(cancellationToken);
		return fallback is Guid providerId ? (providerId, null) : null;
	}

	/// <summary>
	/// Why no new agent should start on a provider right now, if anything holds it: a spent limit, a
	/// rate-limit backoff, a session too full for another job, or the swarm's own usage ceiling.
	/// </summary>
	private async Task<(DateTime Until, string Reason)?> GetUsageHoldAsync(Guid providerId, int? ceilingPercent, CancellationToken cancellationToken)
	{
		var now = DateTime.UtcNow;
		(DateTime Until, string Reason)? hold = null;
		void Consider(DateTime until, string reason)
		{
			if (hold == null || until > hold.Value.Until)
			{
				hold = (until, reason);
			}
		}

		var providerName = await _db.Providers.AsNoTracking()
			.Where(p => p.Id == providerId)
			.Select(p => p.Name)
			.FirstOrDefaultAsync(cancellationToken) ?? "The provider";

		var warning = await _usage.CheckExhaustionAsync(providerId, cancellationToken: cancellationToken);
		if (warning?.IsExhausted == true)
		{
			Consider(warning.ResetTime is DateTime reset && reset > now ? reset.Add(ResetMargin) : now.Add(AutoPilotService.UnknownResetWait),
				$"{providerName} reached its usage limit");
		}

		var summary = await _db.ProviderUsageSummaries.AsNoTracking()
			.FirstOrDefaultAsync(s => s.ProviderId == providerId, cancellationToken);
		if (summary?.NextExecutionAvailableAt is DateTime backoff && backoff > now)
		{
			Consider(backoff, $"{providerName} is rate limited");
		}

		var sessionHold = await ProviderSessionLimitGuard.GetHoldAsync(_db, providerId, now, cancellationToken, countRunningJobs: true);
		if (sessionHold != null)
		{
			Consider(sessionHold.Until.Add(ResetMargin), $"{providerName}'s session is {sessionHold.PercentUsed}% used");
		}

		if (ceilingPercent is int ceiling && summary != null && !ProviderMetering.IsUnmetered(summary.LimitType))
		{
			foreach (var window in summary.LimitWindows)
			{
				if (window == null
					|| !SessionLimitPolicy.IsGuardedScope(window.Scope)
					|| window.HasResetBy(now)
					|| window.PercentUsed is not int percent
					|| percent < ceiling)
				{
					continue;
				}

				Consider(window.ResetTime is DateTime reset ? reset.Add(ResetMargin) : now.Add(AutoPilotService.UnknownResetWait),
					$"{providerName} is at {percent}% of its {DescribeWindow(window)} limit, above this swarm's {ceiling}% ceiling");
			}
		}

		return hold;
	}

	internal static string DescribeWindow(UsageLimitWindow window) => window.Scope switch
	{
		UsageLimitWindowScope.Session => "session",
		UsageLimitWindowScope.Daily => "daily",
		UsageLimitWindowScope.Weekly => "weekly",
		UsageLimitWindowScope.Monthly => "monthly",
		_ => string.IsNullOrWhiteSpace(window.Label) ? "usage" : window.Label!.ToLowerInvariant()
	};
}
