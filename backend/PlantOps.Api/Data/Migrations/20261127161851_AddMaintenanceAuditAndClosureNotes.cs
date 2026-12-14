using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PlantOps.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddMaintenanceAuditAndClosureNotes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CompletedByUserId",
                table: "MaintenanceRecords",
                type: "nvarchar(450)",
                maxLength: 450,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StartedByUserId",
                table: "MaintenanceRecords",
                type: "nvarchar(450)",
                maxLength: 450,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ClosureNotes",
                table: "Alerts",
                type: "nvarchar(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceRecords_CompletedByUserId",
                table: "MaintenanceRecords",
                column: "CompletedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceRecords_StartedByUserId",
                table: "MaintenanceRecords",
                column: "StartedByUserId");

            migrationBuilder.AddForeignKey(
                name: "FK_MaintenanceRecords_AspNetUsers_CompletedByUserId",
                table: "MaintenanceRecords",
                column: "CompletedByUserId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_MaintenanceRecords_AspNetUsers_StartedByUserId",
                table: "MaintenanceRecords",
                column: "StartedByUserId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_MaintenanceRecords_AspNetUsers_CompletedByUserId",
                table: "MaintenanceRecords");

            migrationBuilder.DropForeignKey(
                name: "FK_MaintenanceRecords_AspNetUsers_StartedByUserId",
                table: "MaintenanceRecords");

            migrationBuilder.DropIndex(
                name: "IX_MaintenanceRecords_CompletedByUserId",
                table: "MaintenanceRecords");

            migrationBuilder.DropIndex(
                name: "IX_MaintenanceRecords_StartedByUserId",
                table: "MaintenanceRecords");

            migrationBuilder.DropColumn(
                name: "CompletedByUserId",
                table: "MaintenanceRecords");

            migrationBuilder.DropColumn(
                name: "StartedByUserId",
                table: "MaintenanceRecords");

            migrationBuilder.DropColumn(
                name: "ClosureNotes",
                table: "Alerts");
        }
    }
}
