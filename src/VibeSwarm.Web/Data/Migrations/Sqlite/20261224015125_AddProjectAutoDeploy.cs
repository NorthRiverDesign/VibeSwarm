using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VibeSwarm.Web.Data.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddProjectAutoDeploy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "AutoDeployCheckedAtUtc",
                table: "Projects",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AutoDeployEnabled",
                table: "Projects",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "AutoDeployFrequency",
                table: "Projects",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "AutoDeployHour",
                table: "Projects",
                type: "INTEGER",
                nullable: false,
                defaultValue: 2);

            migrationBuilder.AddColumn<int>(
                name: "AutoDeployMinute",
                table: "Projects",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "AutoDeployNextRunAtUtc",
                table: "Projects",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AutoDeployTrigger",
                table: "Projects",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "AutoDeployWeeklyDay",
                table: "Projects",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<Guid>(
                name: "DeployConflictJobId",
                table: "Projects",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeployError",
                table: "Projects",
                type: "TEXT",
                maxLength: 2000,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AutoDeployCheckedAtUtc",
                table: "Projects");

            migrationBuilder.DropColumn(
                name: "AutoDeployEnabled",
                table: "Projects");

            migrationBuilder.DropColumn(
                name: "AutoDeployFrequency",
                table: "Projects");

            migrationBuilder.DropColumn(
                name: "AutoDeployHour",
                table: "Projects");

            migrationBuilder.DropColumn(
                name: "AutoDeployMinute",
                table: "Projects");

            migrationBuilder.DropColumn(
                name: "AutoDeployNextRunAtUtc",
                table: "Projects");

            migrationBuilder.DropColumn(
                name: "AutoDeployTrigger",
                table: "Projects");

            migrationBuilder.DropColumn(
                name: "AutoDeployWeeklyDay",
                table: "Projects");

            migrationBuilder.DropColumn(
                name: "DeployConflictJobId",
                table: "Projects");

            migrationBuilder.DropColumn(
                name: "DeployError",
                table: "Projects");
        }
    }
}
