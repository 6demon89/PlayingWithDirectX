using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DataGathering.DataContext.Migrations
{
    /// <inheritdoc />
    public partial class init : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BLEDataSet",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RecievedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    DeviceAddress = table.Column<string>(type: "TEXT", nullable: true),
                    Rssi = table.Column<int>(type: "INTEGER", nullable: false),
                    AdvertisementData = table.Column<byte[]>(type: "BLOB", nullable: true),
                    ManufacturerDataHex = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BLEDataSet", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SyncStates",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ApplicationName = table.Column<string>(type: "TEXT", nullable: false),
                    LastSyncTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastSyncId = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SyncStates", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BLEDataSet");

            migrationBuilder.DropTable(
                name: "SyncStates");
        }
    }
}
