using Microsoft.EntityFrameworkCore;
using RedeNerd.Domain.Community;
using RedeNerd.Domain.Identity;
using RedeNerd.Domain.News;
using RedeNerd.Domain.Servers;
using RedeNerd.Infrastructure.Persistence.Entities;

namespace RedeNerd.Infrastructure.Persistence;

/// <summary>
/// The single PostgreSQL context.
///
/// Two rules from ARCHITECTURE.md §10 shape everything here:
///
/// * **Enums as text.** A column like <c>role</c> or <c>status</c> stores
///   <c>'Admin'</c>, not <c>1</c>. A <c>psql</c> session stays readable, adding an
///   enum member does not renumber existing rows, and the value survives a
///   provider or client that has never heard of the enum.
/// * **Migrations only.** No <c>EnsureCreated</c> anywhere. The schema is
///   versioned, reviewed and reversible; a test that silently created tables would
///   prove nothing about the migration that actually ships.
///
/// Parameterised access only — no raw SQL in application code (§11 control 16).
/// </summary>
public sealed class RedeNerdDbContext(DbContextOptions<RedeNerdDbContext> options) : DbContext(options)
{
    public DbSet<UserEntity> Users => Set<UserEntity>();

    public DbSet<RefreshTokenEntity> RefreshTokens => Set<RefreshTokenEntity>();

    public DbSet<TwoFactorRecoveryCodeEntity> TwoFactorRecoveryCodes => Set<TwoFactorRecoveryCodeEntity>();

    public DbSet<PasswordResetTokenEntity> PasswordResetTokens => Set<PasswordResetTokenEntity>();

    public DbSet<ModpackProjectEntity> ModpackProjects => Set<ModpackProjectEntity>();

    public DbSet<ModpackVersionEntity> ModpackVersions => Set<ModpackVersionEntity>();

    public DbSet<ModpackFileEntity> ModpackFiles => Set<ModpackFileEntity>();

    public DbSet<NetworkServerEntity> NetworkServers => Set<NetworkServerEntity>();

    public DbSet<NewsPostEntity> NewsPosts => Set<NewsPostEntity>();

    public DbSet<CommunityLinkEntity> CommunityLinks => Set<CommunityLinkEntity>();

    public DbSet<ProviderStateEntity> ProviderStates => Set<ProviderStateEntity>();

    public DbSet<ProviderCredentialEntity> ProviderCredentials => Set<ProviderCredentialEntity>();

    public DbSet<AuditLogEntity> AuditLogs => Set<AuditLogEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema("public");

        ConfigureEnums(modelBuilder);
        ConfigureIdentity(modelBuilder);
        ConfigureModpacks(modelBuilder);
        ConfigureCatalogue(modelBuilder);
        ConfigureAudit(modelBuilder);
    }

    /// <summary>
    /// Every enum in the model is stored as its own name. The converter is
    /// explicit rather than a convention so that adding an entity cannot silently
    /// fall back to an integer column.
    /// </summary>
    private static void ConfigureEnums(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<UserEntity>()
            .Property(u => u.Role)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        modelBuilder.Entity<UserEntity>()
            .Property(u => u.TwoFactorMethod)
            .HasConversion<string>()
            .HasMaxLength(16)
            .IsRequired();

        modelBuilder.Entity<NetworkServerEntity>()
            .Property(s => s.Status)
            .HasConversion<string>()
            .HasMaxLength(16)
            .IsRequired();

        modelBuilder.Entity<NewsPostEntity>()
            .Property(n => n.Status)
            .HasConversion<string>()
            .HasMaxLength(16)
            .IsRequired();

        modelBuilder.Entity<CommunityLinkEntity>()
            .Property(c => c.Type)
            .HasConversion<string>()
            .HasMaxLength(16)
            .IsRequired();
    }

    private static void ConfigureIdentity(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<UserEntity>(entity =>
        {
            entity.ToTable("users");
            entity.HasKey(u => u.Id);

            // Login and the unique index must agree on the form, so normalisation
            // happens once in UserNames.Normalize and never in a query.
            entity.HasIndex(u => u.UserName).IsUnique().HasDatabaseName("ix_users_user_name");
            // The filter must quote the column exactly as Npgsql creates it. An
            // unquoted `email` folds to lower case, does not match the quoted
            // "Email" column, and the migration fails at apply time — not at
            // build time, and only against a real database.
            entity.HasIndex(u => u.Email)
                .IsUnique()
                .HasDatabaseName("ix_users_email")
                .HasFilter("\"Email\" IS NOT NULL");

            entity.Property(u => u.UserName).HasMaxLength(64).IsRequired();
            entity.Property(u => u.Email).HasMaxLength(320);
            entity.Property(u => u.DisplayName).HasMaxLength(128);
            entity.Property(u => u.AvatarUrl).HasMaxLength(2048);
            entity.Property(u => u.PasswordHash).HasMaxLength(1024).IsRequired();
            entity.Property(u => u.TwoFactorSecret).HasMaxLength(128);

            // A base32 secret is 32 characters for a 160-bit key. The ceiling is a
            // guard, not a target: anything longer is a malformed enrolment, and a
            // column with no limit is an unbounded write to an auth table.
            entity.Property(u => u.PendingTwoFactorSecret).HasMaxLength(128);
        });

        modelBuilder.Entity<RefreshTokenEntity>(entity =>
        {
            entity.ToTable("refresh_tokens");
            entity.HasKey(t => t.Id);

            // The refresh path looks a token up by hash on every request; this is
            // the single hottest index in the auth flow.
            entity.HasIndex(t => t.TokenHash).IsUnique().HasDatabaseName("ix_refresh_tokens_token_hash");
            entity.HasIndex(t => new { t.UserId, t.FamilyId }).HasDatabaseName("ix_refresh_tokens_user_family");
            entity.HasIndex(t => t.ExpiresAt).HasDatabaseName("ix_refresh_tokens_expires_at");

            entity.Property(t => t.TokenHash).HasMaxLength(64).IsRequired();
            entity.Property(t => t.RevokedReason).HasMaxLength(128);
            entity.Property(t => t.CreatedFromIp).HasMaxLength(64);
            entity.Property(t => t.UserAgent).HasMaxLength(512);

            entity.HasOne(t => t.User)
                .WithMany(u => u.RefreshTokens)
                .HasForeignKey(t => t.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TwoFactorRecoveryCodeEntity>(entity =>
        {
            entity.ToTable("two_factor_recovery_codes");
            entity.HasKey(c => c.Id);
            entity.HasIndex(c => new { c.UserId, c.UsedAt }).HasDatabaseName("ix_2fa_recovery_user");

            entity.Property(c => c.CodeHash).HasMaxLength(1024).IsRequired();

            entity.HasOne(c => c.User)
                .WithMany(u => u.RecoveryCodes)
                .HasForeignKey(c => c.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PasswordResetTokenEntity>(entity =>
        {
            entity.ToTable("password_reset_tokens");
            entity.HasKey(t => t.Id);
            entity.HasIndex(t => t.TokenHash).IsUnique().HasDatabaseName("ix_password_reset_token_hash");
            entity.HasIndex(t => t.UserId).HasDatabaseName("ix_password_reset_user");

            entity.Property(t => t.TokenHash).HasMaxLength(64).IsRequired();
            entity.Property(t => t.RequestedFromIp).HasMaxLength(64);

            entity.HasOne(t => t.User)
                .WithMany()
                .HasForeignKey(t => t.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureModpacks(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ModpackProjectEntity>(entity =>
        {
            entity.ToTable("modpack_projects");
            entity.HasKey(p => p.Id);

            // (provider_id, external_id) unique, not (source, external_id):
            // ModpackSource collapses every unknown provider to "Other", so the
            // coarse source alone would let FTB and ATLauncher overwrite each
            // other whenever they both happen to number a project "1".
            entity.HasIndex(p => new { p.ProviderId, p.ExternalId })
                .IsUnique()
                .HasDatabaseName("ix_modpack_projects_provider_external");

            entity.Property(p => p.ProviderId).HasMaxLength(64).IsRequired();
            entity.Property(p => p.Source).HasMaxLength(32).IsRequired();
            entity.Property(p => p.ExternalId).HasMaxLength(256).IsRequired();
            entity.Property(p => p.Slug).HasMaxLength(256);
            entity.Property(p => p.Name).HasMaxLength(256).IsRequired();
            entity.Property(p => p.Description);
            entity.Property(p => p.IconUrl).HasMaxLength(2048);
            entity.Property(p => p.LicenseId).HasMaxLength(64);
            entity.Property(p => p.LicenseName).HasMaxLength(256);
            entity.Property(p => p.LicenseUrl).HasMaxLength(2048);
            entity.Property(p => p.WebsiteUrl).HasMaxLength(2048);
            entity.Property(p => p.SourceUrl).HasMaxLength(2048);
            entity.Property(p => p.MinecraftVersions).HasColumnType("text[]");
            entity.Property(p => p.Loaders).HasColumnType("text[]");

            // jsonb, per §10: the raw provider response is kept for forensics and
            // re-normalisation and is never read by business logic.
            entity.Property(p => p.RawPayload).HasColumnType("jsonb");
        });

        modelBuilder.Entity<ModpackVersionEntity>(entity =>
        {
            entity.ToTable("modpack_versions");
            entity.HasKey(v => v.Id);

            // The version feed for one project, newest first — the launcher's
            // "updates available" path.
            entity.HasIndex(v => new { v.ProjectId, v.PublishedAt })
                .IsDescending(false, true)
                .HasDatabaseName("ix_modpack_versions_project_published");

            entity.HasIndex(v => new { v.ProjectId, v.ExternalVersionId })
                .IsUnique()
                .HasDatabaseName("ix_modpack_versions_project_external");

            entity.Property(v => v.ExternalVersionId).HasMaxLength(256).IsRequired();
            entity.Property(v => v.Name).HasMaxLength(512).IsRequired();
            entity.Property(v => v.ReleaseType).HasMaxLength(16).IsRequired();
            entity.Property(v => v.Changelog);
            entity.Property(v => v.LoaderVersion).HasMaxLength(64);
            entity.Property(v => v.MinecraftVersions).HasColumnType("text[]");
            entity.Property(v => v.Loaders).HasColumnType("text[]");
            entity.Property(v => v.RawPayload).HasColumnType("jsonb");

            entity.HasOne(v => v.Project)
                .WithMany(p => p.Versions)
                .HasForeignKey(v => v.ProjectId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ModpackFileEntity>(entity =>
        {
            entity.ToTable("modpack_files");
            entity.HasKey(f => f.Id);

            // A version's file list is looked up by path during install and repair.
            entity.HasIndex(f => new { f.VersionId, f.Path })
                .IsUnique()
                .HasDatabaseName("ix_modpack_files_version_path");

            entity.Property(f => f.Path).HasMaxLength(1024).IsRequired();
            entity.Property(f => f.DownloadUrl).HasMaxLength(2048);
            entity.Property(f => f.Mirrors).HasColumnType("text[]");
            entity.Property(f => f.Source).HasMaxLength(32);
            entity.Property(f => f.LicenseId).HasMaxLength(64);

            // [{algorithm, value, authoritative}] — a list, because providers
            // publish different algorithms and the policy picks the strongest.
            entity.Property(f => f.Hashes).HasColumnType("jsonb").IsRequired();

            entity.HasOne(f => f.Version)
                .WithMany(v => v.Files)
                .HasForeignKey(f => f.VersionId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureCatalogue(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<NetworkServerEntity>(entity =>
        {
            entity.ToTable("network_servers");
            entity.HasKey(s => s.Id);
            entity.HasIndex(s => new { s.IsVisible, s.SortOrder }).HasDatabaseName("ix_network_servers_visible_order");

            entity.Property(s => s.Name).HasMaxLength(128).IsRequired();
            entity.Property(s => s.Address).HasMaxLength(255).IsRequired();
            entity.Property(s => s.Description).HasMaxLength(2048);
            entity.Property(s => s.BannerUrl).HasMaxLength(2048);
            entity.Property(s => s.IconUrl).HasMaxLength(2048);
            entity.Property(s => s.MinecraftVersion).HasMaxLength(32);
            entity.Property(s => s.Motd).HasMaxLength(512);
            entity.Property(s => s.Mods).HasColumnType("text[]");
            entity.Property(s => s.RequiredModpackName).HasMaxLength(256);
            entity.Property(s => s.ModpackLoaderName).HasMaxLength(64);
        });

        modelBuilder.Entity<NewsPostEntity>(entity =>
        {
            entity.ToTable("news_posts");
            entity.HasKey(n => n.Id);

            // Pinned first, then newest: the exact order the launcher home shows.
            entity.HasIndex(n => new { n.IsPinned, n.PublishedAt })
                .HasDatabaseName("ix_news_posts_pinned_published");

            entity.Property(n => n.Title).HasMaxLength(256).IsRequired();
            entity.Property(n => n.Summary).HasMaxLength(1024);
            entity.Property(n => n.Body);
            entity.Property(n => n.ImageUrl).HasMaxLength(2048);
            entity.Property(n => n.AuthorName).HasMaxLength(128);
            entity.Property(n => n.ExternalUrl).HasMaxLength(2048);

            entity.HasOne(n => n.UpdatedByUser)
                .WithMany()
                .HasForeignKey(n => n.UpdatedByUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<CommunityLinkEntity>(entity =>
        {
            entity.ToTable("community_links");
            entity.HasKey(c => c.Id);
            entity.HasIndex(c => new { c.Enabled, c.SortOrder }).HasDatabaseName("ix_community_links_enabled_order");

            entity.Property(c => c.Name).HasMaxLength(128).IsRequired();
            entity.Property(c => c.Url).HasMaxLength(2048).IsRequired();
            entity.Property(c => c.Description).HasMaxLength(512);
        });

        modelBuilder.Entity<ProviderStateEntity>(entity =>
        {
            entity.ToTable("provider_states");
            entity.HasKey(p => p.ProviderId);
            entity.Property(p => p.ProviderId).HasMaxLength(64).IsRequired();
            entity.Property(p => p.DisplayName).HasMaxLength(128);

            entity.HasOne(p => p.UpdatedByUser)
                .WithMany()
                .HasForeignKey(p => p.UpdatedByUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ProviderCredentialEntity>(entity =>
        {
            entity.ToTable("provider_credentials");
            entity.HasKey(c => c.Id);

            // Ciphertext is never useful in a query, and the plaintext is never
            // stored, so there is deliberately no index on the value.
            entity.HasIndex(c => new { c.ProviderId, c.Label }).HasDatabaseName("ix_provider_credentials_provider");

            entity.Property(c => c.ProviderId).HasMaxLength(64).IsRequired();
            entity.Property(c => c.Label).HasMaxLength(128).IsRequired();
            entity.Property(c => c.ProtectedValue).IsRequired();

            entity.HasOne(c => c.CreatedByUser)
                .WithMany()
                .HasForeignKey(c => c.CreatedByUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });
    }

    private static void ConfigureAudit(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AuditLogEntity>(entity =>
        {
            entity.ToTable("audit_logs");
            entity.HasKey(a => a.Id);

            // §10: audit_logs(created_at desc) — the admin panel's default view.
            entity.HasIndex(a => a.CreatedAt)
                .IsDescending(true)
                .HasDatabaseName("ix_audit_logs_created_at");

            entity.HasIndex(a => new { a.UserId, a.CreatedAt })
                .HasDatabaseName("ix_audit_logs_user_created");

            entity.Property(a => a.Action).HasMaxLength(128).IsRequired();
            entity.Property(a => a.EntityType).HasMaxLength(64);
            entity.Property(a => a.EntityId).HasMaxLength(128);
            entity.Property(a => a.Detail);
            entity.Property(a => a.FailureReason).HasMaxLength(1024);
            entity.Property(a => a.UserName).HasMaxLength(64);
            entity.Property(a => a.IpAddress).HasMaxLength(64);
            entity.Property(a => a.UserAgent).HasMaxLength(512);
            entity.Property(a => a.CorrelationId).HasMaxLength(128);
        });
    }
}
