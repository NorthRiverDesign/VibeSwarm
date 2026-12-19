using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VibeSwarm.Web.Data.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddSwarmRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SwarmRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Goal = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    Status = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    AgentsPerProject = table.Column<int>(type: "INTEGER", nullable: false),
                    MaxAgents = table.Column<int>(type: "INTEGER", nullable: false),
                    UsageCeilingPercent = table.Column<int>(type: "INTEGER", nullable: true),
                    MaxConsecutiveFailures = table.Column<int>(type: "INTEGER", nullable: false),
                    Refill = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    PolishEvery = table.Column<int>(type: "INTEGER", nullable: false),
                    ProfileId = table.Column<Guid>(type: "TEXT", nullable: true),
                    AgentsStarted = table.Column<int>(type: "INTEGER", nullable: false),
                    AgentsSucceeded = table.Column<int>(type: "INTEGER", nullable: false),
                    AgentsFailed = table.Column<int>(type: "INTEGER", nullable: false),
                    ConsecutiveFailures = table.Column<int>(type: "INTEGER", nullable: false),
                    InputTokens = table.Column<long>(type: "INTEGER", nullable: false),
                    OutputTokens = table.Column<long>(type: "INTEGER", nullable: false),
                    CostUsd = table.Column<decimal>(type: "TEXT", precision: 18, scale: 6, nullable: false),
                    PremiumRequests = table.Column<int>(type: "INTEGER", nullable: false),
                    StatusMessage = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    StopReason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    FinishedAt = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SwarmRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SwarmRuns_Profiles_ProfileId",
                        column: x => x.ProfileId,
                        principalTable: "Profiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "SwarmRunAgents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    SwarmRunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
                    JobId = table.Column<Guid>(type: "TEXT", nullable: true),
                    IdeaId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Title = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    Outcome = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    IsPolish = table.Column<bool>(type: "INTEGER", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    FinishedAt = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SwarmRunAgents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SwarmRunAgents_Jobs_JobId",
                        column: x => x.JobId,
                        principalTable: "Jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_SwarmRunAgents_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SwarmRunAgents_SwarmRuns_SwarmRunId",
                        column: x => x.SwarmRunId,
                        principalTable: "SwarmRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SwarmRunProjects",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    SwarmRunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProjectId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AgentGroupId = table.Column<Guid>(type: "TEXT", nullable: false),
                    LeadAskedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    PlanningRounds = table.Column<int>(type: "INTEGER", nullable: false),
                    PlanMisses = table.Column<int>(type: "INTEGER", nullable: false),
                    PlanFailures = table.Column<int>(type: "INTEGER", nullable: false),
                    LastPlannedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ChangesSincePolish = table.Column<int>(type: "INTEGER", nullable: false),
                    IsDone = table.Column<bool>(type: "INTEGER", nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SwarmRunProjects", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SwarmRunProjects_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SwarmRunProjects_SwarmRuns_SwarmRunId",
                        column: x => x.SwarmRunId,
                        principalTable: "SwarmRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SwarmRunAgents_JobId",
                table: "SwarmRunAgents",
                column: "JobId");

            migrationBuilder.CreateIndex(
                name: "IX_SwarmRunAgents_ProjectId",
                table: "SwarmRunAgents",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_SwarmRunAgents_SwarmRunId_Outcome",
                table: "SwarmRunAgents",
                columns: new[] { "SwarmRunId", "Outcome" });

            migrationBuilder.CreateIndex(
                name: "IX_SwarmRunProjects_ProjectId",
                table: "SwarmRunProjects",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_SwarmRunProjects_SwarmRunId_ProjectId",
                table: "SwarmRunProjects",
                columns: new[] { "SwarmRunId", "ProjectId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SwarmRuns_ProfileId",
                table: "SwarmRuns",
                column: "ProfileId");

            migrationBuilder.CreateIndex(
                name: "IX_SwarmRuns_Status",
                table: "SwarmRuns",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SwarmRunAgents");

            migrationBuilder.DropTable(
                name: "SwarmRunProjects");

            migrationBuilder.DropTable(
                name: "SwarmRuns");
        }
    }
}
