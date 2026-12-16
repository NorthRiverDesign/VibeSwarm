using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VibeSwarm.Web.Data.Migrations.MySql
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
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Name = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Goal = table.Column<string>(type: "longtext", maxLength: 2000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Status = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AgentsPerProject = table.Column<int>(type: "int", nullable: false),
                    MaxAgents = table.Column<int>(type: "int", nullable: false),
                    UsageCeilingPercent = table.Column<int>(type: "int", nullable: true),
                    MaxConsecutiveFailures = table.Column<int>(type: "int", nullable: false),
                    Refill = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PolishEvery = table.Column<int>(type: "int", nullable: false),
                    ProfileId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    AgentsStarted = table.Column<int>(type: "int", nullable: false),
                    AgentsSucceeded = table.Column<int>(type: "int", nullable: false),
                    AgentsFailed = table.Column<int>(type: "int", nullable: false),
                    ConsecutiveFailures = table.Column<int>(type: "int", nullable: false),
                    InputTokens = table.Column<long>(type: "bigint", nullable: false),
                    OutputTokens = table.Column<long>(type: "bigint", nullable: false),
                    CostUsd = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false),
                    PremiumRequests = table.Column<int>(type: "int", nullable: false),
                    StatusMessage = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    StopReason = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    FinishedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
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
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "SwarmRunAgents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    SwarmRunId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ProjectId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    JobId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    IdeaId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    Title = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Outcome = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    IsPolish = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    FinishedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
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
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "SwarmRunProjects",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    SwarmRunId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ProjectId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    AgentGroupId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    LeadAskedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    PlanningRounds = table.Column<int>(type: "int", nullable: false),
                    PlanMisses = table.Column<int>(type: "int", nullable: false),
                    PlanFailures = table.Column<int>(type: "int", nullable: false),
                    LastPlannedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    ChangesSincePolish = table.Column<int>(type: "int", nullable: false),
                    IsDone = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Note = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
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
                })
                .Annotation("MySql:CharSet", "utf8mb4");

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
