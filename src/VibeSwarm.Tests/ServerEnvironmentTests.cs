using System.Net;
using System.Net.Sockets;
using Bunit;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using VibeSwarm.Client.Components.Projects;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Services;
using VibeSwarm.Web.Services;

namespace VibeSwarm.Tests;

/// <summary>
/// Server environments: a host jobs reach over ssh with this machine's key, so they can read the
/// real environment's logs, config and data without any secret in the prompt or on disk here.
/// </summary>
public sealed class ServerEnvironmentTests : IDisposable
{
	private readonly string _directory = Path.Combine(Path.GetTempPath(), $"vibeswarm-ssh-tests-{Guid.NewGuid():N}");

	public void Dispose()
	{
		if (Directory.Exists(_directory))
		{
			Directory.Delete(_directory, recursive: true);
		}
	}

	[Theory]
	[InlineData("ssh://deploy@prod.example.com", "deploy@prod.example.com", null)]
	[InlineData("ssh://deploy@prod.example.com:2222", "deploy@prod.example.com", 2222)]
	[InlineData("SSH://prod", "prod", null)]
	[InlineData("ssh://root@[::1]:22", "root@::1", 22)]
	public void Address_ParsesDestinationAndPort(string url, string destination, int? port)
	{
		Assert.True(ServerEnvironmentAddress.TryParse(url, out var address));
		Assert.Equal(destination, address.Destination);
		Assert.Equal(port, address.Port);
	}

	[Theory]
	[InlineData("https://prod.example.com")]
	[InlineData("deploy@prod.example.com")]
	[InlineData("ssh://deploy:secret@prod.example.com")]
	[InlineData("ssh://-oProxyCommand=touch%20x@prod.example.com")]
	[InlineData("ssh://deploy@-oProxyCommand=x")]
	[InlineData("")]
	public void Address_RejectsAnythingSshCouldReadAsAnOptionOrAPassword(string url)
	{
		Assert.False(ServerEnvironmentAddress.TryParse(url, out _));
	}

	[Fact]
	public void InlineCommand_NeverWaitsOnAPrompt()
	{
		Assert.True(ServerEnvironmentAddress.TryParse("ssh://deploy@prod.example.com:2222", out var address));

		Assert.Equal(
			"ssh -o BatchMode=yes -o ConnectTimeout=15 -o StrictHostKeyChecking=accept-new -o ServerAliveInterval=30 -i '/home/a b/key' -p 2222 deploy@prod.example.com",
			address.BuildInlineCommand("/home/a b/key"));
	}

	[Fact]
	public void Variables_GiveAServerItsSshCommand_AndNoLogin()
	{
		var server = Server("Prod box", "ssh://deploy@prod.example.com");
		server.Username = "ignored";
		server.Password = "ignored";
		var credentials = new ProjectEnvironmentCredentialService(
			DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(_directory, "keys"))),
			new FakeServerSsh("/data/ssh/environments/prod"));
		var project = new Project { Name = "Shop", Environments = [server] };

		credentials.PopulateForExecution(project);
		var variables = credentials.BuildJobEnvironmentVariables(project);

		Assert.NotNull(variables);
		Assert.Equal("ssh://deploy@prod.example.com", variables["APP_PROD_BOX_URL"]);
		Assert.Equal("/data/ssh/environments/prod", variables["APP_PROD_BOX_SSH"]);
		Assert.DoesNotContain("APP_PROD_BOX_USERNAME", variables.Keys);
		Assert.DoesNotContain("APP_PROD_BOX_PASSWORD", variables.Keys);
	}

	[Fact]
	public void AppServices_GiveJobsTheWrapperScript_NotTheInlineCommand()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddDataProtection();
		services.AddVibeSwarmData("Data Source=:memory:");
		using var provider = services.BuildServiceProvider();

		var credentials = provider.GetRequiredService<IProjectEnvironmentCredentialService>();
		var serverSsh = typeof(ProjectEnvironmentCredentialService)
			.GetField("_serverSsh", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
			.GetValue(credentials);

		Assert.IsType<EnvironmentAccessService>(serverSsh);
		Assert.Same(provider.GetRequiredService<IEnvironmentAccessService>(), serverSsh);
	}

	[Fact]
	public void Variables_FallBackToTheInlineCommand_AndSkipAServerWithoutAnSshAddress()
	{
		var variables = ProjectEnvironmentVariables.Build(new Project
		{
			Environments =
			[
				Server("Prod box", "ssh://deploy@prod.example.com"),
				Server("Broken", "https://prod.example.com", sortOrder: 1)
			]
		});

		Assert.NotNull(variables);
		Assert.StartsWith("ssh -o BatchMode=yes", variables["APP_PROD_BOX_SSH"]);
		Assert.EndsWith(" deploy@prod.example.com", variables["APP_PROD_BOX_SSH"]);
		Assert.DoesNotContain("APP_BROKEN_SSH", variables.Keys);
	}

	[Fact]
	public void Prompt_NamesTheSshVariable_AndSaysHowToUseIt()
	{
		var job = new Job
		{
			GoalPrompt = "Find out why checkout fails in production.",
			Project = new Project
			{
				Name = "Shop",
				Environments =
				[
					new ProjectEnvironment { Name = "Production", Type = EnvironmentType.Web, Url = "https://shop.example.com", IsEnabled = true, IsPrimary = true },
					Server("Prod box", "ssh://deploy@prod.example.com", sortOrder: 1, notes: "App in /srv/shop; logs in storage/logs.")
				]
			}
		};

		var prompt = PromptBuilder.BuildStructuredPrompt(job, true);

		Assert.Contains("  - Server [Production]: Prod box | URL: ssh://deploy@prod.example.com | Env: APP_PROD_BOX_URL, APP_PROD_BOX_SSH | Notes: App in /srv/shop; logs in storage/logs.", prompt);
		Assert.Contains("\"$APP_PROD_BOX_SSH\" 'tail -n 200 /path/to/app.log'", prompt);
		Assert.Contains("setting names, never secret values", prompt);
		Assert.Contains("Production is live: read its logs and data", prompt);
	}

	[Fact]
	public void Prompt_LeavesOutSshGuidance_WithoutAServer()
	{
		var job = new Job
		{
			GoalPrompt = "Fix the footer.",
			Project = new Project
			{
				Name = "Shop",
				Environments = [new ProjectEnvironment { Name = "Production", Type = EnvironmentType.Web, Url = "https://shop.example.com", IsEnabled = true }]
			}
		};

		Assert.DoesNotContain("_SSH", PromptBuilder.BuildStructuredPrompt(job, true));
	}

	[Fact]
	public void LocalSetupRules_MatchTheDeployedEnvironment_OnlyWhenThereIsOne()
	{
		const string resultFile = "/work/app/.vibeswarm/local-environment.json";

		var withServer = PromptBuilder.BuildLocalEnvironmentSetupRules(resultFile, [Server("Prod box", "ssh://deploy@prod.example.com")]);
		var withWebOnly = PromptBuilder.BuildLocalEnvironmentSetupRules(resultFile,
			[new ProjectEnvironment { Name = "Production", Type = EnvironmentType.Web, Url = "https://shop.example.com", IsEnabled = true }]);
		var withLocalOnly = PromptBuilder.BuildLocalEnvironmentSetupRules(resultFile,
			[new ProjectEnvironment { Name = "Local", Type = EnvironmentType.Web, Stage = EnvironmentStage.Local, Url = "http://localhost:8000", IsEnabled = true }]);

		Assert.Contains("over a Server entry's ssh", withServer);
		Assert.Contains("names only, e.g. sed 's/=.*//' .env", withServer);
		Assert.Contains("Match the deployed environments in <environments> where you can see them", withWebOnly);
		Assert.DoesNotContain("Match the deployed", withLocalOnly);
		Assert.DoesNotContain("Match the deployed", PromptBuilder.BuildLocalEnvironmentSetupRules(resultFile));
		Assert.Contains("never copy production credentials", withServer);
	}

	[Fact]
	public void LocalSetupResult_DoesNotTurnALocalServerIntoTheWebApp()
	{
		var server = Server("Dev box", "ssh://dev@localhost", stage: EnvironmentStage.Local);
		var project = new Project { Name = "Shop", Environments = [server] };

		var local = LocalEnvironmentSetup.ApplyResult(project, new LocalEnvironmentSetupResult { Url = "http://localhost:8000" });

		Assert.NotNull(local);
		Assert.NotSame(server, local);
		Assert.Equal(EnvironmentType.Server, server.Type);
		Assert.Equal(2, project.Environments.Count);
	}

	[Fact]
	public void PrepareSshCommand_WritesAPrivateWrapperThatPassesArgumentsOn()
	{
		if (OperatingSystem.IsWindows())
		{
			return;
		}

		var service = new EnvironmentAccessService(_directory);
		var environment = Server("Prod box", "ssh://deploy@prod.example.com:2222");

		var path = service.PrepareSshCommand(environment);

		Assert.NotNull(path);
		Assert.StartsWith(_directory, path);
		var script = File.ReadAllText(path);
		Assert.StartsWith("#!/bin/sh\n", script);
		Assert.Contains("exec ssh -o BatchMode=yes", script);
		Assert.Contains("-p 2222 deploy@prod.example.com \"$@\"", script);
		Assert.DoesNotContain(" -i ", script);
		Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(path));
		Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
	}

	[Fact]
	public void PrepareSshCommand_UsesVibeSwarmsKey_OnceThereIsOne()
	{
		if (OperatingSystem.IsWindows())
		{
			return;
		}

		var service = new EnvironmentAccessService(_directory);
		Directory.CreateDirectory(_directory);
		File.WriteAllText(service.PrivateKeyPath, "not a real key");

		var script = File.ReadAllText(service.PrepareSshCommand(Server("Prod box", "ssh://deploy@prod.example.com"))!);

		Assert.Contains($"-i {service.PrivateKeyPath} deploy@prod.example.com", script);
	}

	[Fact]
	public void DescribeSshFailure_SaysWhatToDo()
	{
		Assert.True(ServerEnvironmentAddress.TryParse("ssh://deploy@prod.example.com", out var address));

		Assert.Contains("Add the SSH key below to ~/.ssh/authorized_keys for deploy",
			EnvironmentAccessService.DescribeSshFailure(address, "deploy@prod.example.com: Permission denied (publickey)."));
		Assert.Contains("ssh-keygen -R prod.example.com",
			EnvironmentAccessService.DescribeSshFailure(address, "Host key verification failed."));
		Assert.Equal("Couldn't find prod.example.com from this machine.",
			EnvironmentAccessService.DescribeSshFailure(address, "ssh: Could not resolve hostname prod.example.com: Name or service not known"));
	}

	[Fact]
	public async Task Check_RefusesAServerWithoutAnSshAddress()
	{
		var result = await new EnvironmentAccessService(_directory).CheckAsync(new EnvironmentCheckRequest
		{
			Type = EnvironmentType.Server,
			Url = "https://prod.example.com"
		});

		Assert.False(result.Success);
		Assert.Contains("ssh://", result.Message);
	}

	[Fact]
	public async Task Check_ReportsWhetherADatabasePortAcceptsConnections()
	{
		var service = new EnvironmentAccessService(_directory);
		using var listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		var openPort = ((IPEndPoint)listener.LocalEndpoint).Port;

		var open = await service.CheckAsync(new EnvironmentCheckRequest { Type = EnvironmentType.Database, Url = $"mysql://127.0.0.1:{openPort}/app" });
		listener.Stop();
		var closed = await service.CheckAsync(new EnvironmentCheckRequest { Type = EnvironmentType.Database, Url = $"mysql://127.0.0.1:{openPort}/app" });

		Assert.True(open.Success, open.Message);
		Assert.Contains("accepts connections from this machine", open.Message);
		Assert.False(closed.Success);
		Assert.Contains("Add a Server environment", closed.Message);
	}

	[Fact]
	public void Editor_ShowsAServersSshVariable_WithoutALogin()
	{
		using var context = new BunitContext();
		var environment = Server("Prod box", "ssh://deploy@prod.example.com");

		var cut = RenderEditor(context, environment);
		cut.Find("button[aria-expanded]").Click();

		Assert.Empty(cut.FindAll($"#env-username-{environment.Id}"));
		Assert.Contains("Jobs run commands on it with APP_PROD_BOX_SSH", cut.Markup);
		// No access service registered: nothing to check with.
		Assert.Empty(cut.FindAll($"#env-check-{environment.Id}"));
	}

	[Fact]
	public void Editor_ChecksAccess_AndOffersThisMachinesKey()
	{
		using var context = new BunitContext();
		context.JSInterop.Mode = JSRuntimeMode.Loose;
		var access = new FakeAccessService();
		context.Services.AddSingleton<IEnvironmentAccessService>(access);
		var environment = Server("Prod box", "ssh://deploy@prod.example.com");

		var cut = RenderEditor(context, environment);
		cut.Find("button[aria-expanded]").Click();
		cut.WaitForAssertion(() => Assert.Contains("Create key", cut.Markup));

		cut.FindAll("button").Single(button => button.TextContent.Contains("Create key")).Click();
		cut.WaitForAssertion(() => Assert.Equal("ssh-ed25519 AAAA vibeswarm@test", cut.Find($"#env-ssh-key-{environment.Id}").GetAttribute("value")));

		cut.Find($"#env-check-{environment.Id}").Click();
		cut.WaitForAssertion(() => Assert.Contains("Connected as deploy@prod-1.", cut.Markup));
		Assert.Equal(EnvironmentType.Server, access.LastCheck?.Type);
		Assert.Equal("ssh://deploy@prod.example.com", access.LastCheck?.Url);
	}

	private static ProjectEnvironment Server(string name, string url, int sortOrder = 0, string? notes = null, EnvironmentStage stage = EnvironmentStage.Production) => new()
	{
		Id = Guid.NewGuid(),
		Name = name,
		Type = EnvironmentType.Server,
		Stage = stage,
		Url = url,
		Description = notes,
		IsEnabled = true,
		SortOrder = sortOrder
	};

	private static IRenderedComponent<EditForm> RenderEditor(BunitContext context, ProjectEnvironment environment)
	{
		var project = new Project { Name = "Shop", Environments = [environment] };
		return context.Render<EditForm>(parameters => parameters
			.Add(form => form.Model, project)
			.Add<ProjectEnvironmentsEditor, EditContext>(form => form.ChildContent, _ => editor => editor.Add(e => e.Project, project)));
	}

	private sealed class FakeServerSsh(string path) : IServerEnvironmentSsh
	{
		public string? PrepareSshCommand(ProjectEnvironment environment) => path;
	}

	private sealed class FakeAccessService : IEnvironmentAccessService
	{
		private string? _publicKey;

		public EnvironmentCheckRequest? LastCheck { get; private set; }

		public Task<EnvironmentCheckResult> CheckAsync(EnvironmentCheckRequest request, CancellationToken cancellationToken = default)
		{
			LastCheck = request;
			return Task.FromResult(new EnvironmentCheckResult { Success = true, Message = "Connected as deploy@prod-1." });
		}

		public Task<EnvironmentSshKey> GetSshKeyAsync(CancellationToken cancellationToken = default) =>
			Task.FromResult(new EnvironmentSshKey { PublicKey = _publicKey });

		public Task<EnvironmentSshKey> CreateSshKeyAsync(CancellationToken cancellationToken = default)
		{
			_publicKey = "ssh-ed25519 AAAA vibeswarm@test";
			return Task.FromResult(new EnvironmentSshKey { PublicKey = _publicKey });
		}
	}
}
