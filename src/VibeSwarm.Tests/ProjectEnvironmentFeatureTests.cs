using System.IO;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using VibeSwarm.Shared.Data;
using VibeSwarm.Shared.Models;
using VibeSwarm.Shared.Providers;
using VibeSwarm.Shared.Services;
using VibeSwarm.Shared.VersionControl;
using VibeSwarm.Shared.VersionControl.Models;
using VibeSwarm.Web.Services;

namespace VibeSwarm.Tests;

public sealed class ProjectEnvironmentFeatureTests : IDisposable
{
	private readonly SqliteConnection _connection;
	private readonly DbContextOptions<VibeSwarmDbContext> _dbOptions;
	private readonly string _dataProtectionDirectory;

	public ProjectEnvironmentFeatureTests()
	{
		_connection = new SqliteConnection("Data Source=:memory:");
		_connection.Open();

		_dbOptions = new DbContextOptionsBuilder<VibeSwarmDbContext>()
			.UseSqlite(_connection)
			.Options;

		_dataProtectionDirectory = Path.Combine(Path.GetTempPath(), $"vibeswarm-tests-{Guid.NewGuid():N}");
		Directory.CreateDirectory(_dataProtectionDirectory);

		using var dbContext = CreateDbContext();
		dbContext.Database.EnsureCreated();
	}

	[Fact]
	public async Task CreateAsync_EncryptsWebCredentials_AndHydratesClientFields()
	{
		await using var dbContext = CreateDbContext();
		var service = CreateProjectService(dbContext);

		var created = await service.CreateAsync(new Project
		{
			Name = "Environment Project",
			WorkingPath = "/tmp/environment-project",
			Environments =
			[
				new ProjectEnvironment
				{
					Name = "Staging",
					Type = EnvironmentType.Web,
					Url = "https://staging.example.com",
					Username = "tester@example.com",
					Password = "Sup3rSecret!"
				}
			]
		});

		var stored = await dbContext.ProjectEnvironments.AsNoTracking().SingleAsync();
		Assert.NotEqual("tester@example.com", stored.UsernameCiphertext);
		Assert.NotEqual("Sup3rSecret!", stored.PasswordCiphertext);

		var environment = Assert.Single(created.Environments);
		Assert.Equal("tester@example.com", environment.Username);
		Assert.True(environment.HasPassword);
		Assert.Null(environment.Password);
	}

	[Fact]
	public async Task UpdateAsync_BlankPasswordPreservesStoredSecret_AndClearPasswordRemovesIt()
	{
		await using var dbContext = CreateDbContext();
		var service = CreateProjectService(dbContext);

		var created = await service.CreateAsync(new Project
		{
			Name = "Environment Project",
			WorkingPath = "/tmp/environment-project",
			Environments =
			[
				new ProjectEnvironment
				{
					Name = "Preview",
					Type = EnvironmentType.Web,
					Url = "https://preview.example.com",
					Username = "preview-user",
					Password = "InitialPassword!"
				}
			]
		});

		var storedBefore = await dbContext.ProjectEnvironments.AsNoTracking().SingleAsync();
		var originalPasswordCiphertext = storedBefore.PasswordCiphertext;

		var environment = Assert.Single(created.Environments);
		environment.Password = null;
		environment.ClearPassword = false;
		created.Environments = [environment];
		await service.UpdateAsync(created);

		var storedAfterPreserve = await dbContext.ProjectEnvironments.AsNoTracking().SingleAsync();
		Assert.Equal(originalPasswordCiphertext, storedAfterPreserve.PasswordCiphertext);

		environment.ClearPassword = true;
		created.Environments = [environment];
		var updated = await service.UpdateAsync(created);

		var storedAfterClear = await dbContext.ProjectEnvironments.AsNoTracking().SingleAsync();
		Assert.Null(storedAfterClear.PasswordCiphertext);
		Assert.False(Assert.Single(updated.Environments).HasPassword);
	}

	[Fact]
	public async Task UpdateAsync_UsernameCanBeClearedWhileKeepingSavedPassword()
	{
		await using var dbContext = CreateDbContext();
		var service = CreateProjectService(dbContext);

		var created = await service.CreateAsync(new Project
		{
			Name = "Environment Project",
			WorkingPath = "/tmp/environment-project",
			Environments =
			[
				new ProjectEnvironment
				{
					Name = "Preview",
					Type = EnvironmentType.Web,
					Url = "https://preview.example.com",
					Username = "preview-user",
					Password = "InitialPassword!"
				}
			]
		});

		var environment = Assert.Single(created.Environments);
		environment.Username = null;
		environment.Password = null;
		environment.ClearPassword = false;
		created.Environments = [environment];

		var updated = await service.UpdateAsync(created);
		var stored = await dbContext.ProjectEnvironments.AsNoTracking().SingleAsync();

		Assert.Null(stored.UsernameCiphertext);
		Assert.NotNull(stored.PasswordCiphertext);
		Assert.Null(Assert.Single(updated.Environments).Username);
		Assert.True(Assert.Single(updated.Environments).HasPassword);
	}

	[Fact]
	public async Task CreateAsync_WebEnvironment_AllowsPasswordWithoutUsername()
	{
		await using var dbContext = CreateDbContext();
		var service = CreateProjectService(dbContext);

		var created = await service.CreateAsync(new Project
		{
			Name = "Environment Project",
			WorkingPath = "/tmp/environment-project",
			Environments =
			[
				new ProjectEnvironment
				{
					Name = "Preview",
					Type = EnvironmentType.Web,
					Url = "https://preview.example.com",
					Password = "InitialPassword!"
				}
			]
		});

		var stored = await dbContext.ProjectEnvironments.AsNoTracking().SingleAsync();

		Assert.Null(stored.UsernameCiphertext);
		Assert.NotNull(stored.PasswordCiphertext);
		Assert.True(Assert.Single(created.Environments).HasPassword);
	}

	[Fact]
	public async Task CreateAsync_DatabaseEnvironment_EncryptsLogin_AndExportsItToJobs()
	{
		await using var dbContext = CreateDbContext();
		var service = CreateProjectService(dbContext);

		var created = await service.CreateAsync(new Project
		{
			Name = "Environment Project",
			WorkingPath = "/tmp/environment-project",
			Environments =
			[
				new ProjectEnvironment
				{
					Name = "Prod DB",
					Type = EnvironmentType.Database,
					Url = "mysql://db.example.com:3306/app",
					Username = "readonly",
					Password = "DbSecret!"
				}
			]
		});

		var stored = await dbContext.ProjectEnvironments.AsNoTracking().SingleAsync();
		Assert.Equal("mysql://db.example.com:3306/app", stored.Url);
		Assert.NotNull(stored.UsernameCiphertext);
		Assert.NotEqual("DbSecret!", stored.PasswordCiphertext);

		var environment = Assert.Single(created.Environments);
		Assert.Equal("readonly", environment.Username);
		Assert.True(environment.HasPassword);
		Assert.Null(environment.Password);

		var credentialService = CreateCredentialService();
		var forExecution = new Project { Name = "Environment Project", WorkingPath = "/tmp", Environments = [stored] };
		credentialService.PopulateForExecution(forExecution);
		var variables = credentialService.BuildJobEnvironmentVariables(forExecution);

		Assert.NotNull(variables);
		Assert.Equal("mysql://db.example.com:3306/app", variables["APP_PROD_DB_URL"]);
		Assert.Equal("readonly", variables["APP_PROD_DB_USERNAME"]);
		Assert.Equal("DbSecret!", variables["APP_PROD_DB_PASSWORD"]);
		Assert.Equal("DbSecret!", variables["APP_PASSWORD"]);
	}

	[Fact]
	public async Task CreateAsync_ReleaseEnvironment_DropsLogin()
	{
		await using var dbContext = CreateDbContext();
		var service = CreateProjectService(dbContext);

		await service.CreateAsync(new Project
		{
			Name = "Environment Project",
			WorkingPath = "/tmp/environment-project",
			Environments =
			[
				new ProjectEnvironment
				{
					Name = "Releases",
					Type = EnvironmentType.Release,
					Url = "https://github.com/octo/repo/releases",
					Username = "octo",
					Password = "token"
				}
			]
		});

		var stored = await dbContext.ProjectEnvironments.AsNoTracking().SingleAsync();
		Assert.Null(stored.UsernameCiphertext);
		Assert.Null(stored.PasswordCiphertext);
	}

	[Fact]
	public async Task CreateAsync_ServerEnvironment_DropsLogin_AndNeedsAnSshAddress()
	{
		await using var dbContext = CreateDbContext();
		var service = CreateProjectService(dbContext);

		var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(new Project
		{
			Name = "Broken Server Project",
			WorkingPath = "/tmp/broken-server-project",
			Environments = [new ProjectEnvironment { Name = "Prod box", Type = EnvironmentType.Server, Url = "https://prod.example.com" }]
		}));
		Assert.Contains("ssh://", error.Message);

		await service.CreateAsync(new Project
		{
			Name = "Server Project",
			WorkingPath = "/tmp/server-project",
			Environments =
			[
				new ProjectEnvironment
				{
					Name = "Prod box",
					Type = EnvironmentType.Server,
					Url = "ssh://deploy@prod.example.com",
					Username = "deploy",
					Password = "ShouldNotBeStored"
				}
			]
		});

		var stored = await dbContext.ProjectEnvironments.AsNoTracking().SingleAsync();
		Assert.Equal(EnvironmentType.Server, stored.Type);
		Assert.Null(stored.UsernameCiphertext);
		Assert.Null(stored.PasswordCiphertext);
	}

	[Theory]
	[InlineData("mysql://db.example.com:3306/app", true)]
	[InlineData("ssh://deploy@prod.example.com", true)]
	[InlineData("https://app.example.com", true)]
	[InlineData("db.example.com", false)]
	public void Url_AcceptsAnyAbsoluteUrl(string url, bool expectedValid)
	{
		var environment = new ProjectEnvironment { Name = "Target", Url = url };
		var results = new List<System.ComponentModel.DataAnnotations.ValidationResult>();

		var isValid = System.ComponentModel.DataAnnotations.Validator.TryValidateObject(
			environment,
			new System.ComponentModel.DataAnnotations.ValidationContext(environment),
			results,
			validateAllProperties: true);

		Assert.Equal(expectedValid, isValid);
	}

	[Fact]
	public void BuildStructuredPrompt_NamesDatabaseLoginVariables_WithoutTheirValues()
	{
		var job = new Job
		{
			GoalPrompt = "Pull last week's orders from production.",
			Project = new Project
			{
				Name = "Shop",
				Environments =
				[
					new ProjectEnvironment
					{
						Name = "Production",
						Type = EnvironmentType.Web,
						Stage = EnvironmentStage.Production,
						Url = "https://shop.example.com",
						IsPrimary = true,
						IsEnabled = true
					},
					new ProjectEnvironment
					{
						Name = "Prod DB",
						Type = EnvironmentType.Database,
						Stage = EnvironmentStage.Production,
						Url = "mysql://db.example.com:3306/shop",
						Description = "Reach it from the app server.",
						IsEnabled = true,
						SortOrder = 1,
						Username = "readonly-user",
						Password = "DbSecret!"
					}
				]
			}
		};

		var prompt = PromptBuilder.BuildStructuredPrompt(job, true);

		Assert.Contains("Database [Production]: Prod DB | URL: mysql://db.example.com:3306/shop | Env: APP_PROD_DB_URL, APP_PROD_DB_USERNAME, APP_PROD_DB_PASSWORD | Notes: Reach it from the app server.", prompt);
		Assert.Contains("Env: APP_PRODUCTION_URL", prompt);
		Assert.Contains("(APP_URL repeats the first entry's)", prompt);
		Assert.Contains("Production is live: read its logs and data when the task needs it", prompt);
		Assert.DoesNotContain("DbSecret!", prompt);
		Assert.DoesNotContain("readonly-user", prompt);
	}

	[Fact]
	public void BuildStructuredPrompt_ShortensLongNotesInsteadOfDroppingEnvironments()
	{
		var longNotes = string.Concat(Enumerable.Repeat("note ", 200)).Trim();
		var job = new Job
		{
			GoalPrompt = "Check the data.",
			Project = new Project
			{
				Name = "Shop",
				Environments = Enumerable.Range(0, 3)
					.Select(index => new ProjectEnvironment
					{
						Name = $"Environment {index}",
						Type = EnvironmentType.Database,
						Stage = EnvironmentStage.Production,
						Url = $"postgres://db{index}.example.com/shop",
						Description = longNotes,
						IsEnabled = true,
						SortOrder = index
					})
					.ToList()
			}
		};

		var prompt = PromptBuilder.BuildStructuredPrompt(job, true);

		for (var index = 0; index < 3; index++)
		{
			Assert.Contains($"postgres://db{index}.example.com/shop | Env: APP_ENVIRONMENT_{index}_URL", prompt);
		}
		var lines = prompt.Split('\n').Select(line => line.TrimEnd('\r')).ToList();
		// The primary's notes come first and whole; the next one's are shortened to what is left.
		Assert.EndsWith($"| Notes: {longNotes}", lines.Single(line => line.Contains("db0.example.com")));
		var shortened = lines.Single(line => line.Contains("db1.example.com"));
		Assert.Contains("| Notes: note note", shortened);
		Assert.EndsWith("...", shortened);
		Assert.DoesNotContain("omitted for brevity", prompt);
	}

	[Fact]
	public void BuildStructuredPrompt_IncludesEnvironmentContextAndCredentials()
	{
		var job = new Job
		{
			GoalPrompt = "Verify the deployed app works.",
			Project = new Project
			{
				Name = "Web App",
				Description = "A deployed app",
				Environments =
				[
					new ProjectEnvironment
					{
						Name = "Staging",
						Type = EnvironmentType.Web,
						Stage = EnvironmentStage.Development,
						Url = "https://staging.example.com",
						Description = "Use the seeded admin account.",
						IsPrimary = true,
						IsEnabled = true,
						Username = "admin@example.com",
						Password = "StagingPassword!"
					},
					new ProjectEnvironment
					{
						Name = "Releases",
						Type = EnvironmentType.Release,
						Stage = EnvironmentStage.Production,
						Url = "https://github.com/octo/repo/releases",
						IsEnabled = true
					},
					new ProjectEnvironment
					{
						Name = "Local App",
						Type = EnvironmentType.Web,
						Stage = EnvironmentStage.Local,
						Url = "http://localhost:5000",
						IsEnabled = true
					}
				]
			}
		};

		var prompt = PromptBuilder.BuildStructuredPrompt(job, true);

		Assert.Contains("<environments>", prompt);
		Assert.Contains("Use these URLs instead of assuming localhost", prompt);
		Assert.Contains("Production is live: read its logs and data when the task needs it (read-only, light queries), but change, migrate or redeploy it only when the task explicitly asks.", prompt);
		Assert.Contains("Development allows normal testing, changes and redeploys.", prompt);
		Assert.Contains("Local gives immediate feedback", prompt);
		Assert.Contains("Primary Web [Development]: Staging", prompt);
		Assert.Contains("https://staging.example.com", prompt);
		Assert.Contains("Login: Username=admin@example.com, Password=StagingPassword!", prompt);
		Assert.Contains("Web [Local]: Local App", prompt);
		Assert.Contains("http://localhost:5000", prompt);
		Assert.Contains("https://github.com/octo/repo/releases", prompt);
	}

	[Fact]
	public void BuildStructuredPrompt_EnvironmentGuidanceDoesNotCrowdOutEnvironments()
	{
		var stages = new[] { EnvironmentStage.Production, EnvironmentStage.Development, EnvironmentStage.Local, EnvironmentStage.Development };
		var job = new Job
		{
			GoalPrompt = "Verify the deployed app works.",
			Project = new Project
			{
				Name = "Web App",
				Environments = stages
					.Select((stage, index) => new ProjectEnvironment
					{
						Name = $"Environment {index}",
						Type = EnvironmentType.Web,
						Stage = stage,
						Url = $"https://env{index}.example.com",
						Description = "Seeded with demo data; reset nightly.",
						IsEnabled = true,
						SortOrder = index
					})
					.ToList()
			}
		};

		var prompt = PromptBuilder.BuildStructuredPrompt(job, true);

		for (var index = 0; index < stages.Length; index++)
		{
			Assert.Contains($"https://env{index}.example.com", prompt);
		}
		Assert.DoesNotContain("omitted for brevity", prompt);
	}

	[Fact]
	public void BuildStructuredPrompt_IncludesPartialEnvironmentCredentials()
	{
		var job = new Job
		{
			GoalPrompt = "Verify the deployed app works.",
			Project = new Project
			{
				Name = "Web App",
				Environments =
				[
					new ProjectEnvironment
					{
						Name = "Username Only",
						Type = EnvironmentType.Web,
						Stage = EnvironmentStage.Development,
						Url = "https://username-only.example.com",
						IsEnabled = true,
						Username = "admin@example.com"
					},
					new ProjectEnvironment
					{
						Name = "Password Only",
						Type = EnvironmentType.Web,
						Stage = EnvironmentStage.Development,
						Url = "https://password-only.example.com",
						IsEnabled = true,
						Password = "StagingPassword!"
					}
				]
			}
		};

		var prompt = PromptBuilder.BuildStructuredPrompt(job, true);

		Assert.Contains("Login: Username=admin@example.com", prompt);
		Assert.Contains("Login: Password=StagingPassword!", prompt);
	}

	[Fact]
	public void BuildStructuredPrompt_IncludesEnvironmentStageGuidanceOnce()
	{
		var project = new Project
		{
			Name = "Web App",
			WorkingPath = "/tmp/web-app",
			Environments =
			[
				new ProjectEnvironment
				{
					Name = "Production",
					Type = EnvironmentType.Web,
					Stage = EnvironmentStage.Production,
					Url = "https://app.example.com",
					IsEnabled = true
				},
				new ProjectEnvironment
				{
					Name = "Local",
					Type = EnvironmentType.Web,
					Stage = EnvironmentStage.Local,
					Url = "http://localhost:5000",
					IsEnabled = true
				}
			]
		};
		var prompt = PromptBuilder.BuildStructuredPrompt(new Job { GoalPrompt = "Check the app", Project = project });
		var rules = PromptBuilder.BuildSystemPromptRules(project);

		Assert.NotNull(rules);
		Assert.Contains("change, migrate or redeploy it only when the task explicitly asks", prompt);
		Assert.Contains("rebuild, restart services, redeploy, reseed data or wipe the local database", prompt);
		// Stated beside the URLs in the task prompt, not repeated in the system prompt rules.
		Assert.DoesNotContain("redeploy", rules);
	}

	[Fact]
	public void BuildStructuredPrompt_IncludesCredentialUsageGuidance()
	{
		var project = new Project
		{
			Name = "Web App",
			WorkingPath = "/tmp/web-app",
			Environments =
			[
				new ProjectEnvironment
				{
					Name = "Staging",
					Type = EnvironmentType.Web,
					Stage = EnvironmentStage.Development,
					Url = "https://staging.example.com",
					IsEnabled = true,
					Username = "admin@example.com",
					Password = "StagingPassword!"
				}
			]
		};
		var prompt = PromptBuilder.BuildStructuredPrompt(new Job { GoalPrompt = "Check the app", Project = project });
		var rules = PromptBuilder.BuildSystemPromptRules(project);

		Assert.NotNull(rules);
		Assert.Contains("Sign in with a listed login, never a guessed account such as test@test.com.", prompt);
		Assert.Contains("Login: Username=admin@example.com, Password=StagingPassword!", prompt);
		Assert.DoesNotContain("test@test.com", rules);
	}

	[Fact]
	public async Task GenerateMcpConfigJsonAsync_AddsPlaywrightServerWhenWebEnvironmentExists()
	{
		// Skills are no longer translated into MCP servers (they're surfaced to agents via
		// PromptBuilder). This test verifies the remaining MCP responsibility — emitting a
		// Playwright server entry when the project has an enabled web environment.
		var service = new McpConfigService();

		var json = await service.GenerateMcpConfigJsonAsync(new Project
		{
			Name = "Web App",
			WorkingPath = "/tmp/web-app",
			Environments =
			[
				new ProjectEnvironment
				{
					Name = "Production",
					Type = EnvironmentType.Web,
					Url = "https://app.example.com",
					Username = "admin@example.com",
					Password = "ProdPassword!",
					IsEnabled = true
				}
			]
		});

		Assert.NotNull(json);
		Assert.Contains("\"playwright\"", json);
		Assert.Contains("@playwright/mcp@latest", json);
		Assert.DoesNotContain("\"repo-map\"", json);
		Assert.DoesNotContain("\"other-skill\"", json);
		Assert.Contains("\"APP_URL\"", json);
		Assert.Contains("\"admin@example.com\"", json);
	}

	[Fact]
	public async Task GenerateMcpConfigFileAsync_UsesOpenCodeShapeForOpenCodeProvider()
	{
		var service = new McpConfigService();

		var filePath = await service.GenerateMcpConfigFileAsync(
			ProviderType.OpenCode,
			new Project
			{
				Name = "Web App",
				WorkingPath = "/tmp/web-app",
				Environments =
				[
					new ProjectEnvironment
					{
						Name = "Production",
						Type = EnvironmentType.Web,
						Url = "https://app.example.com",
						IsEnabled = true
					}
				]
			});

		Assert.NotNull(filePath);
		var json = await File.ReadAllTextAsync(filePath!);
		Assert.Contains("\"mcp\"", json);
		Assert.Contains("@playwright/mcp@latest", json);
		Assert.Contains("\"PLAYWRIGHT_BROWSERS_PATH\"", json);
		service.CleanupMcpConfigFiles();
	}

	[Fact]
	public async Task GenerateExecutionResourcesAsync_IncludesProjectMcpServersFromDotMcpJson()
	{
		var service = new McpConfigService();
		var workingDirectory = Path.Combine(Path.GetTempPath(), $"vibeswarm-project-mcp-{Guid.NewGuid():N}");
		Directory.CreateDirectory(workingDirectory);
		McpExecutionResources? resources = null;

		try
		{
			await WriteProjectMcpConfigAsync(workingDirectory, """
				{
				  "mcpServers": {
				    "laravel-boost": {
				      "command": "php",
				      "args": ["artisan", "boost:mcp"]
				    }
				  }
				}
				""");

			resources = await service.GenerateExecutionResourcesAsync(
				ProviderType.Claude,
				new Project
				{
					Name = "Laravel App",
					WorkingPath = workingDirectory
				},
				workingDirectory);

			Assert.NotNull(resources);
			Assert.NotNull(resources!.ConfigFilePath);
			using var document = JsonDocument.Parse(await File.ReadAllTextAsync(resources.ConfigFilePath!));
			var server = document.RootElement
				.GetProperty("mcpServers")
				.GetProperty("laravel-boost");

			Assert.Equal("php", server.GetProperty("command").GetString());
			Assert.Equal(
				["artisan", "boost:mcp"],
				server.GetProperty("args").EnumerateArray().Select(value => value.GetString()).ToList());
		}
		finally
		{
			service.CleanupExecutionResources(resources);
			if (Directory.Exists(workingDirectory))
			{
				Directory.Delete(workingDirectory, recursive: true);
			}
		}
	}

	[Fact]
	public async Task GenerateExecutionResourcesAsync_ForOpenCode_MergesProjectMcpServersWithPlaywright()
	{
		var service = new McpConfigService();
		var workingDirectory = Path.Combine(Path.GetTempPath(), $"vibeswarm-project-opencode-mcp-{Guid.NewGuid():N}");
		Directory.CreateDirectory(workingDirectory);
		McpExecutionResources? resources = null;

		try
		{
			await WriteProjectMcpConfigAsync(workingDirectory, """
				{
				  "mcpServers": {
				    "laravel-boost": {
				      "command": "php",
				      "args": ["artisan", "boost:mcp"]
				    }
				  }
				}
				""");

			resources = await service.GenerateExecutionResourcesAsync(
				ProviderType.OpenCode,
				new Project
				{
					Name = "Laravel App",
					WorkingPath = workingDirectory,
					Environments =
					[
						new ProjectEnvironment
						{
							Name = "Production",
							Type = EnvironmentType.Web,
							Url = "https://app.example.com",
							IsEnabled = true,
							IsPrimary = true
						}
					]
				},
				workingDirectory);

			Assert.NotNull(resources);
			Assert.NotNull(resources!.ConfigFilePath);
			using var document = JsonDocument.Parse(await File.ReadAllTextAsync(resources.ConfigFilePath!));
			var mcp = document.RootElement.GetProperty("mcp");

			var laravelBoost = mcp.GetProperty("laravel-boost");
			Assert.Equal("local", laravelBoost.GetProperty("type").GetString());
			Assert.Equal(
				["php", "artisan", "boost:mcp"],
				laravelBoost.GetProperty("command").EnumerateArray().Select(value => value.GetString()).ToList());

			var playwright = mcp.GetProperty("playwright");
			Assert.Equal("local", playwright.GetProperty("type").GetString());
			Assert.Equal(
				["npx", "-y", "@playwright/mcp@latest"],
				playwright.GetProperty("command").EnumerateArray().Select(value => value.GetString()).ToList());
			Assert.Equal(
				"https://app.example.com",
				playwright.GetProperty("environment").GetProperty("APP_URL").GetString());
		}
		finally
		{
			service.CleanupExecutionResources(resources);
			if (Directory.Exists(workingDirectory))
			{
				Directory.Delete(workingDirectory, recursive: true);
			}
		}
	}

	[Fact]
	public async Task GenerateExecutionResourcesAsync_IgnoresInvalidProjectMcpConfig_AndStillGeneratesManagedServers()
	{
		var service = new McpConfigService();
		var workingDirectory = Path.Combine(Path.GetTempPath(), $"vibeswarm-project-invalid-mcp-{Guid.NewGuid():N}");
		Directory.CreateDirectory(workingDirectory);
		McpExecutionResources? resources = null;

		try
		{
			await WriteProjectMcpConfigAsync(workingDirectory, "{ not-valid-json");

			resources = await service.GenerateExecutionResourcesAsync(
				ProviderType.Claude,
				new Project
				{
					Name = "Web App",
					WorkingPath = workingDirectory,
					Environments =
					[
						new ProjectEnvironment
						{
							Name = "Production",
							Type = EnvironmentType.Web,
							Url = "https://app.example.com",
							IsEnabled = true,
							IsPrimary = true
						}
					]
				},
				workingDirectory);

			Assert.NotNull(resources);
			Assert.NotNull(resources!.ConfigFilePath);

			using var document = JsonDocument.Parse(await File.ReadAllTextAsync(resources.ConfigFilePath!));
			Assert.True(document.RootElement.GetProperty("mcpServers").TryGetProperty("playwright", out _));
		}
		finally
		{
			service.CleanupExecutionResources(resources);
			if (Directory.Exists(workingDirectory))
			{
				Directory.Delete(workingDirectory, recursive: true);
			}
		}
	}

	[Fact]
	public async Task GenerateExecutionResourcesAsync_ForCopilot_DoesNotDuplicateProjectMcpServers()
	{
		var repoMapSkill = new Skill
		{
			Id = Guid.NewGuid(),
			Name = "repo-map",
			Description = "Repository navigation help.",
			Content = "Skill content",
			IsEnabled = true
		};
		var service = new McpConfigService();
		var workingDirectory = Path.Combine(Path.GetTempPath(), $"vibeswarm-project-copilot-mcp-{Guid.NewGuid():N}");
		Directory.CreateDirectory(workingDirectory);
		McpExecutionResources? resources = null;

		try
		{
			await WriteProjectMcpConfigAsync(workingDirectory, """
				{
				  "mcpServers": {
				    "playwright": {
				      "command": "npx",
				      "args": ["-y", "@playwright/mcp@latest"]
				    },
				    "repo-map": {
				      "command": "custom-repo-map"
				    }
				  }
				}
				""");

			resources = await service.GenerateExecutionResourcesAsync(
				ProviderType.Copilot,
				new Project
				{
					Name = "Copilot App",
					WorkingPath = workingDirectory,
					AvailableSkills = [repoMapSkill],
					Environments =
					[
						new ProjectEnvironment
						{
							Name = "Production",
							Type = EnvironmentType.Web,
							Url = "https://app.example.com",
							IsEnabled = true,
							IsPrimary = true
						}
					]
				},
				workingDirectory);

			Assert.NotNull(resources);
			Assert.NotNull(resources!.ConfigFilePath);

			using var document = JsonDocument.Parse(await File.ReadAllTextAsync(resources.ConfigFilePath!));
			var mcpServers = document.RootElement.GetProperty("mcpServers");

			// The project's own `playwright` and `repo-map` entries are routed to Copilot
			// via --additional-mcp-config, not merged into our generated file, so they must
			// not appear here. Our generated Playwright entry must still dodge the project's
			// `playwright` name to avoid a cross-file collision at Copilot runtime. Skills
			// are no longer translated into MCP servers at all.
			Assert.False(mcpServers.TryGetProperty("playwright", out _));
			Assert.False(mcpServers.TryGetProperty("repo-map", out _));
			Assert.False(mcpServers.TryGetProperty("repo-map-1", out _));
			Assert.True(mcpServers.TryGetProperty("playwright-1", out var playwrightServer));
			Assert.Equal("npx", playwrightServer.GetProperty("command").GetString());
			Assert.Single(mcpServers.EnumerateObject());
		}
		finally
		{
			service.CleanupExecutionResources(resources);
			if (Directory.Exists(workingDirectory))
			{
				Directory.Delete(workingDirectory, recursive: true);
			}
		}
	}

	[Fact]
	public async Task GenerateExecutionResourcesAsync_StoresPlaywrightArtifactsOutsideWorkingDirectory_AndCleansThemUp()
	{
		var service = new McpConfigService();
		var workingDirectory = Path.Combine(Path.GetTempPath(), $"vibeswarm-browser-test-{Guid.NewGuid():N}");
		Directory.CreateDirectory(workingDirectory);

		try
		{
			var resources = await service.GenerateExecutionResourcesAsync(
				ProviderType.Claude,
				new Project
				{
					Name = "Web App",
					WorkingPath = workingDirectory,
					Environments =
					[
						new ProjectEnvironment
						{
							Name = "Production",
							Type = EnvironmentType.Web,
							Url = "https://app.example.com",
							Username = "admin@example.com",
							Password = "ProdPassword!",
							IsPrimary = true,
							IsEnabled = true
						},
						new ProjectEnvironment
						{
							Name = "Local Dev",
							Type = EnvironmentType.Web,
							Url = "http://localhost:5000",
							IsEnabled = true
						}
					]
				},
				workingDirectory);

			Assert.NotNull(resources);
			Assert.NotNull(resources!.ConfigFilePath);
			Assert.NotNull(resources.BrowserArtifactsDirectory);
			Assert.True(File.Exists(resources.ConfigFilePath));
			Assert.True(Directory.Exists(resources.BrowserArtifactsDirectory));

			var fullWorkingDirectory = Path.GetFullPath(workingDirectory);
			var fullArtifactsDirectory = Path.GetFullPath(resources.BrowserArtifactsDirectory!);
			Assert.False(fullArtifactsDirectory.StartsWith(fullWorkingDirectory, StringComparison.OrdinalIgnoreCase));

			using var document = JsonDocument.Parse(await File.ReadAllTextAsync(resources.ConfigFilePath));
			var playwrightServer = document.RootElement
				.GetProperty("mcpServers")
				.GetProperty("playwright");
			var environment = playwrightServer.GetProperty("env");

			// Browsers come from the shared cache the Settings installer fills, not a per-job download.
			Assert.Equal(BrowserToolsLocator.GetPlaywrightBrowsersPath(), environment.GetProperty("PLAYWRIGHT_BROWSERS_PATH").GetString());
			Assert.Equal(Path.Combine(resources.BrowserArtifactsDirectory!, "tmp"), environment.GetProperty("TMPDIR").GetString());
			Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(environment.GetProperty("TMPDIR").GetString()!), 1, OperatingSystem.IsWindows() ? int.MaxValue : McpConfigService.MaxBrowserTempPathBytes);
			Assert.Equal(Path.Combine(resources.BrowserArtifactsDirectory!, "tmp"), environment.GetProperty("TMP").GetString());
			Assert.Equal(Path.Combine(resources.BrowserArtifactsDirectory!, "tmp"), environment.GetProperty("TEMP").GetString());
			Assert.Equal(Path.Combine(resources.BrowserArtifactsDirectory!, "cache"), environment.GetProperty("XDG_CACHE_HOME").GetString());
			Assert.Equal(Path.Combine(resources.BrowserArtifactsDirectory!, "output"), environment.GetProperty("PLAYWRIGHT_MCP_OUTPUT_DIR").GetString());
			Assert.Equal("https://app.example.com", environment.GetProperty("APP_URL").GetString());
			Assert.Equal("admin@example.com", environment.GetProperty("APP_USERNAME").GetString());
			Assert.Equal("ProdPassword!", environment.GetProperty("APP_PASSWORD").GetString());
			Assert.Equal("https://app.example.com", environment.GetProperty("APP_PRODUCTION_URL").GetString());
			Assert.Equal("admin@example.com", environment.GetProperty("APP_PRODUCTION_USERNAME").GetString());
			Assert.Equal("ProdPassword!", environment.GetProperty("APP_PRODUCTION_PASSWORD").GetString());
			Assert.Equal("http://localhost:5000", environment.GetProperty("APP_LOCAL_DEV_URL").GetString());

			service.CleanupExecutionResources(resources);

			Assert.False(File.Exists(resources.ConfigFilePath));
			Assert.False(Directory.Exists(resources.BrowserArtifactsDirectory));
		}
		finally
		{
			if (Directory.Exists(workingDirectory))
			{
				Directory.Delete(workingDirectory, recursive: true);
			}
		}
	}

	[Theory]
	[InlineData("/tmp/", "/tmp")]
	[InlineData("/var/tmp", "/var/tmp")]
	[InlineData("/var/folders/zz/zyxvpxvq6csfxvn_n0000000000000/T/", "/tmp")]
	[InlineData("/home/someone/.cache/a-long-custom-temporary-directory", "/tmp")]
	public void GetBrowserArtifactsPath_LeavesRoomForTheBrowsersSockets(string temporaryRoot, string expectedRoot)
	{
		if (OperatingSystem.IsWindows())
		{
			return;
		}

		var path = McpConfigService.GetBrowserArtifactsPath(temporaryRoot);

		Assert.Equal(expectedRoot, Path.GetDirectoryName(path));
		// 103 bytes is macOS's limit, the shortest one.
		var socketPath = Path.Combine(path, "tmp", "org.chromium.Chromium.XXXXXX", "SingletonSocket");
		Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(socketPath), 1, 103);
		Assert.NotEqual(path, McpConfigService.GetBrowserArtifactsPath(temporaryRoot));
	}

	[Theory]
	[InlineData(ProviderType.Claude)]
	[InlineData(ProviderType.Copilot)]
	[InlineData(ProviderType.OpenCode)]
	public async Task GenerateExecutionResourcesAsync_WithBrowser_GivesProjectWithoutWebEnvironmentPlaywright(ProviderType providerType)
	{
		var service = new McpConfigService();
		var workingDirectory = Path.Combine(Path.GetTempPath(), $"vibeswarm-browser-tools-{Guid.NewGuid():N}");
		Directory.CreateDirectory(workingDirectory);
		McpExecutionResources? resources = null;

		try
		{
			resources = await service.GenerateExecutionResourcesAsync(
				providerType,
				new Project { Name = "Api", WorkingPath = workingDirectory },
				workingDirectory,
				browserExecutablePath: "/usr/bin/chromium");

			Assert.NotNull(resources?.ConfigFilePath);
			Assert.NotNull(resources!.BrowserArtifactsDirectory);

			using var document = JsonDocument.Parse(await File.ReadAllTextAsync(resources.ConfigFilePath!));
			List<string?> command;
			JsonElement environment;
			if (providerType == ProviderType.OpenCode)
			{
				var server = document.RootElement.GetProperty("mcp").GetProperty("playwright");
				command = server.GetProperty("command").EnumerateArray().Select(value => value.GetString()).ToList();
				environment = server.GetProperty("environment");
			}
			else
			{
				var server = document.RootElement.GetProperty("mcpServers").GetProperty("playwright");
				command = [server.GetProperty("command").GetString(), .. server.GetProperty("args").EnumerateArray().Select(value => value.GetString())];
				environment = server.GetProperty("env");
			}

			Assert.Equal(
				["npx", "-y", "@playwright/mcp@latest", "--browser", "chromium", "--executable-path", "/usr/bin/chromium", "--headless", "--isolated"],
				command);
			Assert.Equal(BrowserToolsLocator.GetPlaywrightBrowsersPath(), environment.GetProperty("PLAYWRIGHT_BROWSERS_PATH").GetString());
			Assert.False(environment.TryGetProperty("APP_URL", out _));
		}
		finally
		{
			service.CleanupExecutionResources(resources);
			Directory.Delete(workingDirectory, recursive: true);
		}
	}

	[Fact]
	public async Task GenerateExecutionResourcesAsync_WithoutBrowserOrWebEnvironment_SkipsPlaywright()
	{
		var service = new McpConfigService();

		var resources = await service.GenerateExecutionResourcesAsync(
			ProviderType.Claude,
			new Project { Name = "Api", WorkingPath = Path.Combine(Path.GetTempPath(), $"vibeswarm-missing-{Guid.NewGuid():N}") });

		Assert.Null(resources);
	}

	[Fact]
	public async Task GenerateExecutionResourcesAsync_ForCopilot_CreatesBashEnvFile_AndCleansItUp()
	{
		var service = new McpConfigService();

		var resources = await service.GenerateExecutionResourcesAsync(ProviderType.Copilot);

		if (OperatingSystem.IsWindows())
		{
			// On Windows no bash env file is created; with no MCP needs the service returns null.
			Assert.Null(resources);
			return;
		}

		Assert.NotNull(resources);
		Assert.Null(resources!.ConfigFilePath);
		Assert.Null(resources.BrowserArtifactsDirectory);
		Assert.NotNull(resources.BashEnvFilePath);
		Assert.True(File.Exists(resources.BashEnvFilePath));

		var content = await File.ReadAllTextAsync(resources.BashEnvFilePath!);
		Assert.Contains("export PATH='", content);
		Assert.Contains("command -v fdfind", content);
		Assert.Contains("fd() { command fdfind \"$@\"; }", content);

		service.CleanupExecutionResources(resources);

		Assert.False(File.Exists(resources.BashEnvFilePath));
	}

	[Fact]
	public async Task CreateAsync_MultipleEnvironments_NonPrimaryIsPrimary_False_Inserts()
	{
		// Regression: HasDefaultValue(false) on IsPrimary caused EF Core to omit
		// the column from INSERT when the value was false. The DB had no DEFAULT
		// clause, resulting in a NOT NULL constraint error (500).
		await using var dbContext = CreateDbContext();
		var service = CreateProjectService(dbContext);

		var created = await service.CreateAsync(new Project
		{
			Name = "Multi Env Project",
			WorkingPath = "/tmp/multi-env",
			Environments =
			[
				new ProjectEnvironment
				{
					Name = "Production",
					Type = EnvironmentType.Web,
					Stage = EnvironmentStage.Production,
					Url = "https://prod.example.com",
					IsPrimary = true,
					IsEnabled = true
				},
				new ProjectEnvironment
				{
					Name = "Staging",
					Type = EnvironmentType.Web,
					Stage = EnvironmentStage.Development,
					Url = "https://staging.example.com",
					IsPrimary = false,
					IsEnabled = true
				}
			]
		});

		var environments = await dbContext.ProjectEnvironments
			.AsNoTracking()
			.OrderBy(e => e.SortOrder)
			.ToListAsync();

		Assert.Equal(2, environments.Count);
		Assert.True(environments[0].IsPrimary);
		Assert.False(environments[1].IsPrimary);
		Assert.Equal(EnvironmentStage.Production, environments[0].Stage);
		Assert.Equal(EnvironmentStage.Development, environments[1].Stage);
	}

	[Fact]
	public async Task UpdateAsync_AddSecondEnvironment_NonPrimary_Succeeds()
	{
		// Regression: Adding a second environment where IsPrimary = false would
		// fail on INSERT due to missing DB DEFAULT for the IsPrimary column.
		await using var dbContext = CreateDbContext();
		var service = CreateProjectService(dbContext);

		var created = await service.CreateAsync(new Project
		{
			Name = "Single Env Project",
			WorkingPath = "/tmp/single-env",
			Environments =
			[
				new ProjectEnvironment
				{
					Name = "Production",
					Type = EnvironmentType.Web,
					Stage = EnvironmentStage.Production,
					Url = "https://prod.example.com",
					IsPrimary = true,
					IsEnabled = true
				}
			]
		});

		var env = Assert.Single(created.Environments);
		created.Environments = new List<ProjectEnvironment>
		{
			env,
			new ProjectEnvironment
			{
				Name = "Staging",
				Type = EnvironmentType.Web,
				Stage = EnvironmentStage.Local,
				Url = "https://staging.example.com",
				IsPrimary = false,
				IsEnabled = true
			}
		};

		var updated = await service.UpdateAsync(created);

		Assert.Equal(2, updated.Environments.Count);
		Assert.Single(updated.Environments, e => e.IsPrimary);
		Assert.Single(updated.Environments, e => !e.IsPrimary);
		Assert.Contains(updated.Environments, e => e.Stage == EnvironmentStage.Local);
	}

	[Fact]
	public async Task UpdateAsync_AddFirstEnvironment_SeparateContexts_Succeeds()
	{
		// Simulate the real-world flow: project created in one request,
		// environment added in a separate request (different DbContext).
		Guid projectId;

		// Request 1: Create a project with no environments
		{
			await using var ctx = CreateDbContext();
			var svc = CreateProjectService(ctx);
			var created = await svc.CreateAsync(new Project
			{
				Name = "Fresh Project",
				WorkingPath = "/tmp/fresh"
			});
			projectId = created.Id;
		}

		// Request 2: Load the project, add an environment, save
		{
			await using var ctx = CreateDbContext();
			var svc = CreateProjectService(ctx);

			// Simulates what the client does: GET project, add env, PUT project
			var project = await svc.GetByIdAsync(projectId);
			Assert.NotNull(project);

			// Simulate a JSON round-trip (client serializes properties it knows about)
			var roundTripped = new Project
			{
				Id = project!.Id,
				Name = project.Name,
				Description = project.Description,
				WorkingPath = project.WorkingPath,
				IsActive = project.IsActive,
				ProviderSelections = project.ProviderSelections
					.Select(ps => new ProjectProvider
					{
						Id = ps.Id,
						ProjectId = ps.ProjectId,
						ProviderId = ps.ProviderId,
						Priority = ps.Priority,
						IsEnabled = ps.IsEnabled,
						PreferredModelId = ps.PreferredModelId,
						CreatedAt = ps.CreatedAt,
						UpdatedAt = ps.UpdatedAt
					}).ToList(),
				Environments = new List<ProjectEnvironment>
				{
					new()
					{
						Id = Guid.NewGuid(),
						Name = "Staging",
						Type = EnvironmentType.Web,
						Stage = EnvironmentStage.Development,
						Url = "https://staging.example.com",
						IsEnabled = true,
						IsPrimary = true
					}
				}
			};

			var updated = await svc.UpdateAsync(roundTripped);

			var env = Assert.Single(updated.Environments);
			Assert.Equal("Staging", env.Name);
			Assert.True(env.IsPrimary);
			Assert.Equal(EnvironmentStage.Development, env.Stage);
		}

		// Verify the environment is persisted
		{
			await using var ctx = CreateDbContext();
			var envs = await ctx.ProjectEnvironments.AsNoTracking().ToListAsync();
			Assert.Single(envs);
		}
	}

	[Fact]
	public async Task UpdateAsync_AddFirstEnvironment_WithProviderSelections_SeparateContexts_Succeeds()
	{
		// When saving environments, the client also sends back provider selections.
		// This test verifies that both collections are handled correctly in separate contexts.
		Guid projectId;
		Guid providerId;

		// Setup: Create a provider
		{
			await using var ctx = CreateDbContext();
			var provider = new Provider
			{
				Name = "Test Provider",
				Type = ProviderType.Claude,
				IsEnabled = true
			};
			ctx.Providers.Add(provider);
			await ctx.SaveChangesAsync();
			providerId = provider.Id;
		}

		// Request 1: Create a project with a provider selection
		{
			await using var ctx = CreateDbContext();
			var svc = CreateProjectService(ctx);
			var created = await svc.CreateAsync(new Project
			{
				Name = "Project With Provider",
				WorkingPath = "/tmp/with-provider",
				ProviderSelections =
				[
					new ProjectProvider
					{
						ProviderId = providerId,
						Priority = 0,
						IsEnabled = true
					}
				]
			});
			projectId = created.Id;
			Assert.Single(created.ProviderSelections);
		}

		// Request 2: Load the project, add an environment, send back with existing provider selections
		{
			await using var ctx = CreateDbContext();
			var svc = CreateProjectService(ctx);

			var project = await svc.GetByIdAsync(projectId);
			Assert.NotNull(project);

			// Simulate client round-trip: reconstruct from JSON-like data
			var roundTripped = new Project
			{
				Id = project!.Id,
				Name = project.Name,
				Description = project.Description,
				WorkingPath = project.WorkingPath,
				IsActive = project.IsActive,
				ProviderSelections = project.ProviderSelections
					.Select(ps => new ProjectProvider
					{
						Id = ps.Id,
						ProjectId = ps.ProjectId,
						ProviderId = ps.ProviderId,
						Priority = ps.Priority,
						IsEnabled = ps.IsEnabled,
						PreferredModelId = ps.PreferredModelId,
						CreatedAt = ps.CreatedAt,
						UpdatedAt = ps.UpdatedAt
					}).ToList(),
				Environments = new List<ProjectEnvironment>
				{
					new()
					{
						Id = Guid.NewGuid(),
						Name = "Production",
						Type = EnvironmentType.Web,
						Url = "https://prod.example.com",
						IsEnabled = true,
						IsPrimary = true
					}
				}
			};

			var updated = await svc.UpdateAsync(roundTripped);

			Assert.Single(updated.Environments);
			Assert.Single(updated.ProviderSelections);
		}
	}

	[Fact]
	public void BuildJobEnvironmentVariables_ReturnsNullForProjectWithNoEnvironments()
	{
		var service = CreateCredentialService();
		var result = service.BuildJobEnvironmentVariables(new Project { Name = "Empty", WorkingPath = "/tmp" });
		Assert.Null(result);
	}

	[Fact]
	public void BuildJobEnvironmentVariables_SkipsDisabledEnvironments()
	{
		var service = CreateCredentialService();
		var project = new Project
		{
			Name = "Test",
			WorkingPath = "/tmp",
			Environments =
			[
				new ProjectEnvironment
				{
					Name = "Production",
					Url = "https://prod.example.com",
					IsEnabled = false,
					IsPrimary = true
				}
			]
		};

		var result = service.BuildJobEnvironmentVariables(project);
		Assert.Null(result);
	}

	[Fact]
	public void BuildJobEnvironmentVariables_ExposesPrimaryShortcutsAndNamedVars()
	{
		var service = CreateCredentialService();
		var project = new Project
		{
			Name = "Test",
			WorkingPath = "/tmp",
			Environments =
			[
				new ProjectEnvironment
				{
					Name = "Production",
					Type = EnvironmentType.Web,
					Url = "https://prod.example.com",
					Username = "admin",
					Password = "secret",
					IsEnabled = true,
					IsPrimary = true
				},
				new ProjectEnvironment
				{
					Name = "Local Dev",
					Type = EnvironmentType.Web,
					Url = "http://localhost:3000",
					IsEnabled = true,
					IsPrimary = false
				}
			]
		};

		var result = service.BuildJobEnvironmentVariables(project);

		Assert.NotNull(result);
		// Primary shortcuts
		Assert.Equal("https://prod.example.com", result["APP_URL"]);
		Assert.Equal("admin", result["APP_USERNAME"]);
		Assert.Equal("secret", result["APP_PASSWORD"]);
		// Named vars for primary environment
		Assert.Equal("https://prod.example.com", result["APP_PRODUCTION_URL"]);
		Assert.Equal("admin", result["APP_PRODUCTION_USERNAME"]);
		Assert.Equal("secret", result["APP_PRODUCTION_PASSWORD"]);
		// Named vars for secondary environment (name sanitized: "Local Dev" -> "LOCAL_DEV")
		Assert.Equal("http://localhost:3000", result["APP_LOCAL_DEV_URL"]);
		Assert.False(result.ContainsKey("APP_LOCAL_DEV_USERNAME"));
		Assert.False(result.ContainsKey("APP_LOCAL_DEV_PASSWORD"));
	}

	[Fact]
	public void BuildJobEnvironmentVariables_FirstEnvironmentBecomesShortcutWhenNoPrimary()
	{
		var service = CreateCredentialService();
		var project = new Project
		{
			Name = "Test",
			WorkingPath = "/tmp",
			Environments =
			[
				new ProjectEnvironment
				{
					Name = "Staging",
					Url = "https://staging.example.com",
					IsEnabled = true,
					IsPrimary = false
				}
			]
		};

		var result = service.BuildJobEnvironmentVariables(project);

		Assert.NotNull(result);
		Assert.Equal("https://staging.example.com", result["APP_URL"]);
		Assert.Equal("https://staging.example.com", result["APP_STAGING_URL"]);
	}

	[Fact]
	public void JobEnvironmentSnapshot_FromProject_ReturnsEmptyForNull()
	{
		var result = JobEnvironmentSnapshot.FromProject(null);
		Assert.Empty(result);
	}

	[Fact]
	public void JobEnvironmentSnapshot_FromProject_CapturesEnabledEnvironments()
	{
		var project = new Project
		{
			Name = "Test",
			WorkingPath = "/tmp",
			Environments =
			[
				new ProjectEnvironment
				{
					Name = "Production",
					Type = EnvironmentType.Web,
					Stage = EnvironmentStage.Production,
					Url = "https://prod.example.com",
					IsPrimary = true,
					IsEnabled = true
				},
				new ProjectEnvironment
				{
					Name = "Disabled",
					Type = EnvironmentType.Web,
					Stage = EnvironmentStage.Development,
					Url = "https://disabled.example.com",
					IsEnabled = false
				},
				new ProjectEnvironment
				{
					Name = "Local",
					Type = EnvironmentType.Web,
					Stage = EnvironmentStage.Local,
					Url = "http://localhost:5000",
					IsEnabled = true
				}
			]
		};

		var snapshots = JobEnvironmentSnapshot.FromProject(project);

		Assert.Equal(2, snapshots.Count);
		Assert.Equal("Production", snapshots[0].Name);
		Assert.True(snapshots[0].IsPrimary);
		Assert.Equal(EnvironmentType.Web, snapshots[0].Type);
		Assert.Equal(EnvironmentStage.Production, snapshots[0].Stage);
		Assert.Equal("https://prod.example.com", snapshots[0].Url);
		Assert.Equal("Local", snapshots[1].Name);
		Assert.False(snapshots[1].IsPrimary);
	}

	[Fact]
	public void JobEnvironmentSnapshot_FromProject_ExcludesCredentials()
	{
		var project = new Project
		{
			Name = "Test",
			WorkingPath = "/tmp",
			Environments =
			[
				new ProjectEnvironment
				{
					Name = "Production",
					Type = EnvironmentType.Web,
					Url = "https://prod.example.com",
					Username = "admin@example.com",
					Password = "SuperSecret!",
					IsEnabled = true
				}
			]
		};

		var snapshots = JobEnvironmentSnapshot.FromProject(project);
		var json = System.Text.Json.JsonSerializer.Serialize(snapshots);

		Assert.Single(snapshots);
		Assert.DoesNotContain("admin@example.com", json);
		Assert.DoesNotContain("SuperSecret!", json);
	}

	[Fact]
	public void Job_EnvironmentSnapshots_DeserializesFromJson()
	{
		var snapshots = new List<JobEnvironmentSnapshot>
		{
			new() { Name = "Production", Url = "https://prod.example.com", Type = EnvironmentType.Web, Stage = EnvironmentStage.Production, IsPrimary = true },
			new() { Name = "Local", Url = "http://localhost:5000", Type = EnvironmentType.Web, Stage = EnvironmentStage.Local, IsPrimary = false }
		};

		var job = new Job
		{
			GoalPrompt = "Test",
			EnvironmentsJson = System.Text.Json.JsonSerializer.Serialize(snapshots),
			PlaywrightEnabled = true,
			EnvironmentCount = 2
		};

		var result = job.EnvironmentSnapshots;
		Assert.Equal(2, result.Count);
		Assert.Equal("Production", result[0].Name);
		Assert.True(result[0].IsPrimary);
		Assert.Equal("Local", result[1].Name);
		Assert.False(result[1].IsPrimary);
	}

	[Fact]
	public void Job_EnvironmentSnapshots_ReturnsEmptyForNullJson()
	{
		var job = new Job { GoalPrompt = "Test", EnvironmentsJson = null };
		Assert.Empty(job.EnvironmentSnapshots);
	}

	[Fact]
	public void Job_EnvironmentSnapshots_ReturnsEmptyForInvalidJson()
	{
		var job = new Job { GoalPrompt = "Test", EnvironmentsJson = "not valid json" };
		Assert.Empty(job.EnvironmentSnapshots);
	}

	[Fact]
	public void BuildStructuredPrompt_IncludesPlaywrightGuidance_WhenWebEnvironmentsExist()
	{
		var project = new Project
		{
			Name = "Web App",
			WorkingPath = "/tmp/web-app",
			Environments =
			[
				new ProjectEnvironment
				{
					Name = "Production",
					Type = EnvironmentType.Web,
					Stage = EnvironmentStage.Production,
					Url = "https://app.example.com",
					IsEnabled = true
				}
			]
		};
		var prompt = PromptBuilder.BuildStructuredPrompt(new Job { GoalPrompt = "Check the app", Project = project });
		var rules = PromptBuilder.BuildSystemPromptRules(project);

		Assert.NotNull(rules);
		Assert.Contains("Use Playwright MCP for web environments.", prompt);
		Assert.Contains("instead of assuming localhost", prompt);
		Assert.DoesNotContain("guessed account", prompt);
		Assert.DoesNotContain("Playwright MCP", rules);
	}

	[Fact]
	public void BuildStructuredPrompt_OmitsPlaywright_WhenNoWebEnvironments()
	{
		var project = new Project
		{
			Name = "CLI App",
			WorkingPath = "/tmp/cli-app",
			Environments =
			[
				new ProjectEnvironment
				{
					Name = "Release",
					Type = EnvironmentType.Release,
					Stage = EnvironmentStage.Production,
					Url = "https://github.com/example/releases",
					IsEnabled = true
				}
			]
		};
		var prompt = PromptBuilder.BuildStructuredPrompt(new Job { GoalPrompt = "Check the app", Project = project });
		var rules = PromptBuilder.BuildSystemPromptRules(project);

		Assert.NotNull(rules);
		Assert.Contains("<environments>", prompt);
		Assert.DoesNotContain("Playwright MCP", prompt);
		Assert.DoesNotContain("Playwright MCP", rules);
	}

	[Fact]
	public async Task GenerateMcpConfigJsonAsync_ReturnsNull_WhenOnlySkillsArePresent()
	{
		// Skills are no longer MCP servers — they're surfaced to agents via the system prompt.
		// When a project has only skills (no web environment, no project .mcp.json), the MCP
		// service should have nothing to emit and return null.
		var testSkill = new Skill
		{
			Id = Guid.NewGuid(),
			Name = "test-skill",
			Description = "CLI guidance.",
			Content = "content",
			IsEnabled = true
		};
		var service = new McpConfigService();

		var json = await service.GenerateMcpConfigJsonAsync(new Project
		{
			Name = "CLI App",
			WorkingPath = "/tmp/cli-app",
			AvailableSkills = [testSkill],
			Environments =
			[
				new ProjectEnvironment
				{
					Name = "Release",
					Type = EnvironmentType.Release,
					Url = "https://github.com/example/releases",
					IsEnabled = true
				}
			]
		});

		Assert.Null(json);
	}

	[Fact]
	public async Task GenerateMcpConfigJsonAsync_DoesNotEmitSkillsAsMcpServers()
	{
		// Locks in the contract that skills are *never* translated into MCP server entries,
		// regardless of agent assignment or enabled state. Skills live on disk and are
		// referenced via the system prompt; MCP is reserved for Playwright and project-
		// configured external servers.
		var assignedSkill = new Skill
		{
			Id = Guid.NewGuid(),
			Name = "bootstrap-ui",
			Description = "Bootstrap UI guidance.",
			Content = "Bootstrap content",
			IsEnabled = true
		};
		var service = new McpConfigService();

		var json = await service.GenerateMcpConfigJsonAsync(new Project
		{
			Name = "Scoped Skills",
			WorkingPath = "/tmp/scoped-skills",
			AvailableSkills = [assignedSkill],
			Environments =
			[
				// Web env exists so we still generate a Playwright MCP entry — giving us a
				// non-null JSON to inspect for the negative skill assertion.
				new ProjectEnvironment
				{
					Name = "Production",
					Type = EnvironmentType.Web,
					Url = "https://app.example.com",
					IsEnabled = true
				}
			]
		});

		Assert.NotNull(json);
		Assert.Contains("\"playwright\"", json);
		Assert.DoesNotContain("\"bootstrap-ui\"", json);
		Assert.DoesNotContain("vibeswarm-skill", json);
	}

	private ProjectEnvironmentCredentialService CreateCredentialService()
	{
		var dataProtectionProvider = DataProtectionProvider.Create(new DirectoryInfo(_dataProtectionDirectory));
		return new ProjectEnvironmentCredentialService(dataProtectionProvider);
	}

	private static Task WriteProjectMcpConfigAsync(string workingDirectory, string json)
	{
		return File.WriteAllTextAsync(Path.Combine(workingDirectory, ".mcp.json"), json.Trim());
	}

	private VibeSwarmDbContext CreateDbContext() => new(_dbOptions);

	private ProjectService CreateProjectService(VibeSwarmDbContext dbContext)
	{
		var dataProtectionProvider = DataProtectionProvider.Create(new DirectoryInfo(_dataProtectionDirectory));
		var credentialService = new ProjectEnvironmentCredentialService(dataProtectionProvider);
		return new ProjectService(dbContext, credentialService, new NoOpVersionControlService());
	}

	public void Dispose()
	{
		_connection.Dispose();
		if (Directory.Exists(_dataProtectionDirectory))
		{
			Directory.Delete(_dataProtectionDirectory, recursive: true);
		}
	}

	private sealed class NoOpVersionControlService : FakeVersionControlServiceBase
	{
		public override Task<bool> IsGitAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
		public override Task<bool> IsGitRepositoryAsync(string workingDirectory, CancellationToken cancellationToken = default) => Task.FromResult(false);
		public override Task<string?> GetCurrentCommitHashAsync(string workingDirectory, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
		public override Task<string?> GetCurrentBranchAsync(string workingDirectory, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
		public override Task<string?> GetRemoteUrlAsync(string workingDirectory, string remoteName = "origin", CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
		public override Task<bool> HasUncommittedChangesAsync(string workingDirectory, CancellationToken cancellationToken = default) => Task.FromResult(false);
		public override Task<IReadOnlyList<string>> GetChangedFilesAsync(string workingDirectory, string? baseCommit = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
		public override Task<string?> GetWorkingDirectoryDiffAsync(string workingDirectory, string? baseCommit = null, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
		public override Task<string?> GetCommitRangeDiffAsync(string workingDirectory, string fromCommit, string? toCommit = null, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
		public override Task<GitDiffSummary?> GetDiffSummaryAsync(string workingDirectory, string? baseCommit = null, CancellationToken cancellationToken = default) => Task.FromResult<GitDiffSummary?>(null);
		public override Task<IReadOnlyList<GitBranchInfo>> GetBranchesAsync(string workingDirectory, bool includeRemote = true, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<GitBranchInfo>>([]);
		public override string? ExtractGitHubRepository(string? remoteUrl) => null;
		public override Task<GitWorkingTreeStatus> GetWorkingTreeStatusAsync(string workingDirectory, CancellationToken cancellationToken = default) => Task.FromResult(new GitWorkingTreeStatus());
		public override Task<bool> IsGitHubCliAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
		public override Task<bool> IsGitHubCliAuthenticatedAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
		public override Task<IReadOnlyDictionary<string, string>> GetRemotesAsync(string workingDirectory, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
	}
}
