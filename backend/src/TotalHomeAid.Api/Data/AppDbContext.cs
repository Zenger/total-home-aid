using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TotalHomeAid.Api.Catalog;

namespace TotalHomeAid.Api.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>(options), IDataProtectionKeyContext
{
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();
    public DbSet<Job> Jobs => Set<Job>();
    public DbSet<JobService> JobServices => Set<JobService>();
    public DbSet<JobMedia> JobMedia => Set<JobMedia>();
    public DbSet<MediaFile> MediaFiles => Set<MediaFile>();
    public DbSet<Quote> Quotes => Set<Quote>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<MessageAttachment> MessageAttachments => Set<MessageAttachment>();
    public DbSet<ContractorService> ContractorServices => Set<ContractorService>();
    public DbSet<DeviceToken> DeviceTokens => Set<DeviceToken>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<AppUser>(user =>
        {
            user.Property(u => u.FirstName).HasMaxLength(100);
            user.Property(u => u.LastName).HasMaxLength(100);
            user.Property(u => u.AccountType).HasConversion<string>().HasMaxLength(20);
            user.Property(u => u.DisabledReason).HasMaxLength(500);
            user.HasIndex(u => u.NormalizedEmail).IsUnique();
            user.HasIndex(u => u.CreatedAt);
        });

        builder.Entity<UserSession>(session =>
        {
            session.Property(s => s.DeviceName).HasMaxLength(100);
            session.Property(s => s.RevokedReason).HasMaxLength(200);
            session.HasOne(s => s.User).WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
            session.HasIndex(s => new { s.UserId, s.RevokedAt });
        });

        ConfigureMarketplace(builder);

        builder.Entity<RefreshToken>(token =>
        {
            token.Property(t => t.TokenHash).HasMaxLength(64);
            token.HasIndex(t => t.TokenHash).IsUnique();
            token.HasOne(t => t.Session).WithMany(s => s.RefreshTokens).HasForeignKey(t => t.SessionId).OnDelete(DeleteBehavior.Cascade);
        });
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder conventions)
    {
        // Store enums by name so the database stays readable and reordering an enum is safe.
        conventions.Properties<PropertyType>().HaveConversion<string>().HaveMaxLength(20);
        conventions.Properties<JobStatus>().HaveConversion<string>().HaveMaxLength(20);
        conventions.Properties<Confidence>().HaveConversion<string>().HaveMaxLength(10);
        conventions.Properties<MeasurementMethod>().HaveConversion<string>().HaveMaxLength(10);
        conventions.Properties<MediaKind>().HaveConversion<string>().HaveMaxLength(10);
        conventions.Properties<QuoteStatus>().HaveConversion<string>().HaveMaxLength(20);
        conventions.Properties<QuoteAvailability>().HaveConversion<string>().HaveMaxLength(20);
        conventions.Properties<DevicePlatform>().HaveConversion<string>().HaveMaxLength(10);
        conventions.Properties<ServiceType>().HaveConversion<string>().HaveMaxLength(30);
    }

    private static void ConfigureMarketplace(ModelBuilder builder)
    {
        builder.Entity<Job>(job =>
        {
            job.Property(j => j.Name).HasMaxLength(120);
            job.Property(j => j.Notes).HasMaxLength(4000);
            job.Property(j => j.ScopeHash).HasMaxLength(64);
            job.HasOne(j => j.Customer).WithMany().HasForeignKey(j => j.CustomerId).OnDelete(DeleteBehavior.Restrict);
            job.OwnsOne(j => j.Address, a =>
            {
                a.Property(x => x.Line1).HasMaxLength(200);
                a.Property(x => x.Line2).HasMaxLength(200);
                a.Property(x => x.City).HasMaxLength(100);
                a.Property(x => x.Region).HasMaxLength(100);
                a.Property(x => x.PostalCode).HasMaxLength(20);
            });
            job.OwnsOne(j => j.Acceptance, a =>
            {
                a.Property(x => x.AppVersion).HasMaxLength(50);
                a.Property(x => x.TermsVersion).HasMaxLength(50);
                a.Property(x => x.ClientScopeHash).HasMaxLength(128);
                a.Property(x => x.IpAddress).HasMaxLength(64);
            });
            job.Navigation(j => j.Acceptance).IsRequired();
            job.HasMany(j => j.Services).WithOne().HasForeignKey(s => s.JobId).OnDelete(DeleteBehavior.Cascade);
            job.HasMany(j => j.Media).WithOne().HasForeignKey(m => m.JobId).OnDelete(DeleteBehavior.Cascade);
            job.HasMany(j => j.Quotes).WithOne(q => q.Job).HasForeignKey(q => q.JobId).OnDelete(DeleteBehavior.Cascade);
            job.HasIndex(j => new { j.CustomerId, j.CreatedAt });
            job.HasIndex(j => new { j.Status, j.PreferredStart });
        });

        builder.Entity<JobService>(service =>
        {
            service.Property(s => s.Measurement).HasColumnType("jsonb").HasConversion(JsonColumn.Converter<MeasurementData>(), JsonColumn.Comparer<MeasurementData>());
            service.Property(s => s.Answers).HasColumnType("jsonb").HasConversion(JsonColumn.Converter<Dictionary<string, JsonElement>>(), JsonColumn.Comparer<Dictionary<string, JsonElement>>());
            service.HasIndex(s => s.ServiceType);
        });

        builder.Entity<JobMedia>(media =>
        {
            media.HasKey(m => new { m.JobId, m.MediaId });
            media.HasOne(m => m.Media).WithMany().HasForeignKey(m => m.MediaId).OnDelete(DeleteBehavior.Restrict);
            media.HasIndex(m => m.MediaId).IsUnique();
        });

        builder.Entity<MediaFile>(media =>
        {
            media.Property(m => m.ContentType).HasMaxLength(100);
            media.Property(m => m.ThumbnailContentType).HasMaxLength(100);
            media.Property(m => m.StorageKey).HasMaxLength(300);
            media.Property(m => m.ThumbnailKey).HasMaxLength(300);
            media.HasIndex(m => new { m.AttachedAt, m.CreatedAt });
            media.HasIndex(m => m.OwnerId);
        });

        builder.Entity<Quote>(quote =>
        {
            quote.Property(q => q.Notes).HasMaxLength(2000);
            quote.HasOne(q => q.Contractor).WithMany().HasForeignKey(q => q.ContractorId).OnDelete(DeleteBehavior.Restrict);
            quote.HasIndex(q => new { q.JobId, q.ContractorId }).IsUnique();
            quote.HasIndex(q => q.ContractorId);
        });

        builder.Entity<Conversation>(conversation =>
        {
            conversation.HasOne(c => c.Job).WithMany().HasForeignKey(c => c.JobId).OnDelete(DeleteBehavior.Cascade);
            conversation.HasOne(c => c.Customer).WithMany().HasForeignKey(c => c.CustomerId).OnDelete(DeleteBehavior.Restrict);
            conversation.HasOne(c => c.Contractor).WithMany().HasForeignKey(c => c.ContractorId).OnDelete(DeleteBehavior.Restrict);
            conversation.HasMany(c => c.Messages).WithOne(m => m.Conversation).HasForeignKey(m => m.ConversationId).OnDelete(DeleteBehavior.Cascade);
            conversation.HasIndex(c => new { c.JobId, c.ContractorId }).IsUnique();
            conversation.HasIndex(c => c.CustomerId);
            conversation.HasIndex(c => c.ContractorId);
        });

        builder.Entity<Message>(message =>
        {
            message.Property(m => m.Body).HasMaxLength(4000);
            message.HasMany(m => m.Attachments).WithOne().HasForeignKey(a => a.MessageId).OnDelete(DeleteBehavior.Cascade);
            message.HasIndex(m => new { m.ConversationId, m.CreatedAt });
        });

        builder.Entity<MessageAttachment>(attachment =>
        {
            attachment.HasKey(a => new { a.MessageId, a.MediaId });
            attachment.HasOne(a => a.Media).WithMany().HasForeignKey(a => a.MediaId).OnDelete(DeleteBehavior.Restrict);
            attachment.HasIndex(a => a.MediaId).IsUnique();
        });

        builder.Entity<ContractorService>(service =>
        {
            service.HasKey(s => new { s.ContractorId, s.ServiceType });
            service.HasOne<AppUser>().WithMany().HasForeignKey(s => s.ContractorId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<DeviceToken>(device =>
        {
            device.Property(d => d.Token).HasMaxLength(512);
            device.HasIndex(d => d.Token).IsUnique();
            device.HasIndex(d => d.UserId);
            device.HasOne(d => d.Session).WithMany().HasForeignKey(d => d.SessionId).OnDelete(DeleteBehavior.Cascade);
            device.HasOne<AppUser>().WithMany().HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
