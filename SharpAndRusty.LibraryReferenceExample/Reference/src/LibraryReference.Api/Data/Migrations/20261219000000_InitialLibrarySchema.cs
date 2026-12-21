using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace LibraryReference.Api.Data.Migrations;

/// <inheritdoc />
public partial class InitialLibrarySchema : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "books",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                title = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                author = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                description = table.Column<string>(type: "text", nullable: true),
                year_of_publication = table.Column<int>(type: "integer", nullable: true),
                available = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP"),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP"),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_books", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "users",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                full_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                email = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                password_hash = table.Column<string>(type: "text", nullable: false),
                role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, defaultValue: "Reader"),
                is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP"),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP"),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_users", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "borrowed_books",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                book_id = table.Column<int>(type: "integer", nullable: false),
                user_id = table.Column<int>(type: "integer", nullable: false),
                borrowed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP"),
                due_date = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                returned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                returned_by_user_id = table.Column<int>(type: "integer", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_borrowed_books", x => x.id);
                table.ForeignKey(
                    name: "FK_borrowed_books_books_book_id",
                    column: x => x.book_id,
                    principalTable: "books",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_borrowed_books_users_returned_by_user_id",
                    column: x => x.returned_by_user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_borrowed_books_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "reminders",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                user_id = table.Column<int>(type: "integer", nullable: false),
                book_id = table.Column<int>(type: "integer", nullable: true),
                sent_by_user_id = table.Column<int>(type: "integer", nullable: false),
                message = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP"),
                read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_reminders", x => x.id);
                table.ForeignKey(
                    name: "FK_reminders_books_book_id",
                    column: x => x.book_id,
                    principalTable: "books",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_reminders_users_sent_by_user_id",
                    column: x => x.sent_by_user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_reminders_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "idx_books_deleted_at",
            table: "books",
            column: "deleted_at");

        migrationBuilder.CreateIndex(
            name: "IX_borrowed_books_returned_by_user_id",
            table: "borrowed_books",
            column: "returned_by_user_id");

        migrationBuilder.CreateIndex(
            name: "idx_borrowed_books_user_id",
            table: "borrowed_books",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "idx_one_active_borrow_per_book",
            table: "borrowed_books",
            column: "book_id",
            unique: true,
            filter: "returned_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_reminders_book_id",
            table: "reminders",
            column: "book_id");

        migrationBuilder.CreateIndex(
            name: "IX_reminders_sent_by_user_id",
            table: "reminders",
            column: "sent_by_user_id");

        migrationBuilder.CreateIndex(
            name: "idx_reminders_user_id",
            table: "reminders",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "idx_unique_active_user_email",
            table: "users",
            column: "email",
            unique: true,
            filter: "deleted_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "idx_users_deleted_at",
            table: "users",
            column: "deleted_at");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "reminders");
        migrationBuilder.DropTable(name: "borrowed_books");
        migrationBuilder.DropTable(name: "books");
        migrationBuilder.DropTable(name: "users");
    }
}
