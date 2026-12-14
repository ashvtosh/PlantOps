using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PlantOps.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddMachineSimulation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsSimulated",
                table: "Machines",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "SimulationScenario",
                table: "Machines",
                type: "nvarchar(24)",
                maxLength: 24,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsSimulated",
                table: "Machines");

            migrationBuilder.DropColumn(
                name: "SimulationScenario",
                table: "Machines");
        }
    }
}
