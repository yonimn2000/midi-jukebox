using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MidiJukebox.Migrations
{
    /// <inheritdoc />
    public partial class Playlists : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Playlists",
                columns: table => new
                {
                    PlaylistID = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Playlists", x => x.PlaylistID);
                });

            migrationBuilder.CreateTable(
                name: "PlaylistMidis",
                columns: table => new
                {
                    PlaylistMidiID = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PlaylistID = table.Column<int>(type: "INTEGER", nullable: false),
                    MidiID = table.Column<int>(type: "INTEGER", nullable: false),
                    Order = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlaylistMidis", x => x.PlaylistMidiID);
                    table.ForeignKey(
                        name: "FK_PlaylistMidis_Midis_MidiID",
                        column: x => x.MidiID,
                        principalTable: "Midis",
                        principalColumn: "MidiFileID",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_PlaylistMidis_Playlists_PlaylistID",
                        column: x => x.PlaylistID,
                        principalTable: "Playlists",
                        principalColumn: "PlaylistID",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PlaylistMidis_MidiID",
                table: "PlaylistMidis",
                column: "MidiID");

            migrationBuilder.CreateIndex(
                name: "IX_PlaylistMidis_PlaylistID",
                table: "PlaylistMidis",
                column: "PlaylistID");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PlaylistMidis");

            migrationBuilder.DropTable(
                name: "Playlists");
        }
    }
}
