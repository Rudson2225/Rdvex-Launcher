using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace RedeNerd.Infrastructure.Persistence.Migrations;

/// <summary>
/// Stages a two-factor enrolment before it is committed.
///
/// <c>PendingTwoFactorSecret</c> and <c>PendingTwoFactorStartedAt</c> hold a secret
/// that has been generated but not yet confirmed by the user. Both are nullable on
/// purpose: null is the ordinary state, and a column that is only meaningful while an
/// enrolment is in flight must not force every account to carry a value that means
/// nothing. The timestamp is what lets an unfinished enrolment be discarded instead of
/// sitting in the row forever.
/// </summary>
[DbContext(typeof(RedeNerdDbContext))]
[Migration("20260925222042_StageTwoFactorEnrolment")]
public class StageTwoFactorEnrolment : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "PendingTwoFactorSecret",
            table: "users",
            type: "character varying(128)",
            maxLength: 128,
            nullable: true,
            defaultValue: null,
            comment: null);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "PendingTwoFactorStartedAt",
            table: "users",
            type: "timestamp with time zone",
            nullable: true,
            defaultValue: null,
            comment: null);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "PendingTwoFactorSecret",
            table: "users",
            schema: "public");

        migrationBuilder.DropColumn(
            name: "PendingTwoFactorStartedAt",
            table: "users",
            schema: "public");
    }
}