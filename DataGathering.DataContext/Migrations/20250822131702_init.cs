// ============================================================================
// File: 20250822131702_init.cs
// Purpose: Initial Entity Framework Core database migration generated on
//          2025-08-22. Defines how to create ("Up") and remove ("Down") the
//          original SQLite tables ("BLEDataSet" and "SyncStates").
// Solution Role: Part of DataGathering.DataContext's EF Core migration history.
//                Migrations track database schema changes over time as code
//                so databases can be created or upgraded reproducibly.
// ============================================================================

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DataGathering.DataContext.Migrations
{
    /// <summary>
    /// Initial EF Core migration that creates the <c>BLEDataSet</c> and <c>SyncStates</c> tables in SQLite.
    /// Marked <c>partial</c> because EF Core splits a migration across two files: this file holds the
    /// <c>Up</c>/<c>Down</c> instructions, while the companion <c>.Designer.cs</c> file holds snapshot metadata.
    /// </summary>
    public partial class init : Migration
    {
        /// <summary>
        /// Applies the migration by creating the initial database tables when upgrading the schema.
        /// </summary>
        /// <param name="migrationBuilder">EF Core helper object used to describe table and constraint creation operations.</param>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Create the "BLEDataSet" table to store captured Bluetooth Low Energy advertisement packets.
            migrationBuilder.CreateTable(
                name: "BLEDataSet",
                // Define each column using a lambda expression (table => new { ... }) specifying SQLite types and nullability.
                columns: table => new
                {
                    // Auto-incrementing integer primary key column.
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    // Timestamp stored as ISO-8601 text in SQLite.
                    RecievedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    // Optional Bluetooth MAC address string.
                    DeviceAddress = table.Column<string>(type: "TEXT", nullable: true),
                    // Signal strength (RSSI) integer.
                    Rssi = table.Column<int>(type: "INTEGER", nullable: false),
                    // Optional raw advertisement bytes stored as a SQLite BLOB.
                    AdvertisementData = table.Column<byte[]>(type: "BLOB", nullable: true),
                    // Optional hex-encoded manufacturer payload string.
                    ManufacturerDataHex = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    // Mark "Id" as the primary key constraint named "PK_BLEDataSet".
                    table.PrimaryKey("PK_BLEDataSet", x => x.Id);
                });

            // Create the "SyncStates" table originally used to track sync checkpoints by application name.
            migrationBuilder.CreateTable(
                name: "SyncStates",
                columns: table => new
                {
                    // Auto-incrementing integer primary key column.
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    // Required name of the application whose sync state is recorded.
                    ApplicationName = table.Column<string>(type: "TEXT", nullable: false),
                    // Timestamp of the last completed synchronization.
                    LastSyncTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    // Last 64-bit record ID processed during synchronization.
                    LastSyncId = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    // Mark "Id" as the primary key constraint named "PK_SyncStates".
                    table.PrimaryKey("PK_SyncStates", x => x.Id);
                });
        }

        /// <summary>
        /// Reverts the migration by dropping the tables created in <c>Up</c> when rolling back the schema.
        /// </summary>
        /// <param name="migrationBuilder">EF Core helper object used to issue table-removal operations.</param>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Remove the "BLEDataSet" table from SQLite if rolling back this migration.
            migrationBuilder.DropTable(
                name: "BLEDataSet");

            // Remove the "SyncStates" table from SQLite if rolling back this migration.
            migrationBuilder.DropTable(
                name: "SyncStates");
        }
    }
}
