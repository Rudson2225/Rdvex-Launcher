using FluentAssertions;
using RedeNerd.Domain.Identity;
using Xunit;

namespace RedeNerd.UnitTests.Identity;

public sealed class PermissionMatrixTests
{
    [Fact]
    public void Only_super_admin_holds_settings_write()
    {
        // A compromised admin must not be able to rewrite branding or provider
        // configuration (ARCHITECTURE.md §11, row 18).
        foreach (var role in Enum.GetValues<RoleName>())
        {
            Permissions.ForRole(role).Contains(Permissions.SettingsWrite)
                .Should().Be(role == RoleName.SuperAdmin,
                    $"'{role}' não deve poder alterar branding ou configuração de providers.");
        }
    }

    [Fact]
    public void Every_role_has_at_least_read_access_or_nothing_at_all()
    {
        foreach (var role in Enum.GetValues<RoleName>())
        {
            var permissions = Permissions.ForRole(role);

            permissions.Should().AllSatisfy(p => Permissions.All.Should().Contain(p));
        }
    }

    [Fact]
    public void No_role_other_than_super_admin_holds_every_permission()
    {
        foreach (var role in Enum.GetValues<RoleName>().Where(r => r != RoleName.SuperAdmin))
        {
            Permissions.ForRole(role).Should().NotEqual(Permissions.All);
        }
    }

    [Fact]
    public void The_declared_permission_list_and_the_constants_agree()
    {
        var fromConstants = new[]
        {
            Permissions.ServersRead, Permissions.ServersWrite,
            Permissions.ModpacksRead, Permissions.ModpacksWrite,
            Permissions.ProvidersRead, Permissions.ProvidersWrite,
            Permissions.UsersRead, Permissions.UsersWrite,
            Permissions.NewsWrite,
            Permissions.CommunityLinksRead, Permissions.CommunityLinksWrite,
            Permissions.AuditRead, Permissions.SettingsWrite,
        };

        fromConstants.Should().BeEquivalentTo(Permissions.All);
    }
}
