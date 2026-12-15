using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Messenger.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRoomCryptoParameters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "key_size_bytes",
                table: "rooms",
                type: "integer",
                nullable: false,
                defaultValue: 16);

            migrationBuilder.AddColumn<int>(
                name: "rounds",
                table: "rooms",
                type: "integer",
                nullable: true);

            migrationBuilder.Sql(
                "UPDATE rooms SET rounds = 12 WHERE algorithm = 'Rc5';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "key_size_bytes",
                table: "rooms");

            migrationBuilder.DropColumn(
                name: "rounds",
                table: "rooms");
        }
    }
}
