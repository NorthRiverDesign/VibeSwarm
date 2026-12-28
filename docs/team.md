# Profiles and the team

## Profiles

A **profile** names one provider, one model and one reasoning level, such as *Deep thinker* or
*Quick fixer*. Wherever VibeSwarm asks who should run something (a job, a retry, a template, a
schedule, auto-pilot, Start all, a role on the team) it asks for a profile rather than for a
provider and a model. Every provider has a
default profile that follows its own default model and reasoning. Add more on the **Profiles**
page, or pick **New profile…** from any profile list. Open a profile there and press **Make
default** to give its provider a different default; what already uses the old one stays on it.
Editing a profile updates everything that uses it; deleting one moves what used it to its
provider's default profile.

Each project's settings show its **Team**: who works on its jobs.

- **Build** runs each job. Every project has its own builder, with fallbacks on other providers
  for when the first can't run.
- **Work as a team** is one switch, off by default. Turn it on and two more roles join the
  builder on every job:
  - the **Lead** plans each job before the builder starts, and suggests what to build next;
  - the **Reviewer** checks each job before its work is delivered.

The Lead and the Reviewer are set once, for every project, under **Settings → Team**. A project
can put its own profile in either role; picking *Team's* again goes back to following the team.
Changing the team in Settings reaches every project that follows it.

So a short prompt can be planned by a large model at high reasoning, built by your everyday
builder and checked by a cheaper, different model. The Lead needs Claude Code or Copilot. The
Reviewer also takes an inference profile, such as Grok, which sees only the change rather than
the repository.

Two more project settings take an inference profile, or leave the work to the coding provider:
who suggests ideas, and who writes commit messages. A schedule, auto-pilot and Start all run on
the project's Build profile unless you pick another for them.

A job runs on its project's Build profile unless you pick another when you create it. A job
remembers the profile it was asked to run on, and its page shows that name ahead of the provider
and model that ran, which differ once a job has moved to a fallback.

## The team at work

A job on a project that works as a team is a short prompt turned into a chain: the Lead plans
it, the builder builds it one step at a time, the Reviewer checks each step, and the Lead checks
the result. The Lead and the Reviewer run read-only (Claude Code or Copilot with their write
tools blocked), and nothing either does can stop a job.

1. **Plan.** The Lead reads the code and writes a brief (the outcome, the acceptance criteria,
   what matters and what to leave alone) and an ordered list of **steps**, each with what to do
   and how to tell it is done. It decides how many: one for a small change, eight at most. If
   the Lead can't plan (it is turned off, near its usage limit, or gives no answer within 30
   minutes) the builder works from your prompt in one go and the job says *Plan skipped* and why.
2. **Build, one step at a time.** Each step is a fresh agent session, so a long job never runs
   its context down. The builder is given your prompt, the brief, the whole list, a short note
   from each earlier step, and its own step. It ends with a note for the next one.
3. **Review each step.** The project's build and tests run, then the Reviewer reads that step's
   change against what the step was to do. The reviewer is a Claude or Copilot CLI that can
   open files, or an inference provider that sees only the diff. Problems go back into the
   step's own session, at most twice. Review never holds work back: if the reviewer is near its
   usage limit, fails or gives no verdict, the step stands and the job says why.
4. **Check.** After the last step the Lead reads the result against its brief. It passes the
   job, or adds up to three more steps and the chain carries on; it has its say twice at most.
   A one-step job skips this.
5. **Deliver.** One build check, one commit named by the Lead for the whole job, one push.

The job's page lists the steps as they go: done, building or waiting, each opening to what it
was to do, the note its builder left and what review made of it. While the job is working you
can **skip** a step that hasn't started and **add a step** of your own to the end. Nothing waits
for your approval.

The work is saved after every step, and a chain that stops part-way keeps what it did:

- **A restart, a power cut or a usage limit** leaves the job paused or queued, and it carries on
  in the step it was on. Stopped while the Lead was checking, it goes back to the check; nothing
  is built twice.
- **Retry**, on a job that failed, was stopped or ran into its time limit, carries on at the
  first step not finished, from the work the finished steps saved. That step starts over in a
  fresh session. So does a move to a fallback Build profile.
- **Between two steps** the builder's usage is read, the way it is before a job starts. If a new
  job would be made to wait, the chain stops there and is queued again: it carries on with a
  fallback, or once the usage resets, instead of running dry in the middle of a step.
- **A follow-up** on the job is planned afresh. The steps already built stay listed as its
  record, and the new plan's steps follow them.
- **A new prompt** on a job that hasn't finished is a different job: it is planned afresh.

A job is worked by the team when its project works as a team, unless you turn **Work as a
team** off for that one job when you create it. Three kinds always run on the builder alone: a
merge, an environment set-up job, and the copies of a job run as parallel instances.

**What next.** The Lead also suggests ideas. A Lead review copies the branch jobs deliver to, as
it is on origin, and reads it alongside the project memory, recent job outcomes, unresolved
review findings and an optional **Direction** you write on the project. It returns a short
report and up to eight ideas, each with a goal and acceptance criteria. They wait under
**Suggested by Lead** on the project page until you approve them. Dismissed ones are never
suggested again.

On the Auto-Pilot tab, **Ideas → Only ones I approve** makes auto-pilot run only ideas you typed
or approved. When none are left, it asks the Lead for more, tells you once, and waits.
