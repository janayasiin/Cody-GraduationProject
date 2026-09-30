using CodyPlus.DAL.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace CodyPlus.DAL.Data;

public class ApplicationDbContext : IdentityDbContext<ApplicationUser>
{
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<PasswordResetChallenge> PasswordResetChallenges => Set<PasswordResetChallenge>();

    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
        : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<ApplicationUser>().ToTable("Users");
        builder.Entity<IdentityRole>().ToTable("Roles");
        builder.Entity<IdentityUserRole<string>>().ToTable("UserRoles");
        builder.Entity<IdentityUserClaim<string>>().ToTable("UserClaims");
        builder.Entity<IdentityUserLogin<string>>().ToTable("UserLogins");
        builder.Entity<IdentityRoleClaim<string>>().ToTable("RoleClaims");
        builder.Entity<IdentityUserToken<string>>().ToTable("UserTokens");

        builder.Entity<PasswordResetChallenge>(entity =>
        {
            entity.ToTable("PasswordResetChallenges");
            entity.HasKey(challenge => challenge.UserId);
            entity.Property(challenge => challenge.CodeHash).HasMaxLength(256).IsRequired();
            entity.Property(challenge => challenge.SecurityStamp).HasMaxLength(256).IsRequired();
            entity.Property(challenge => challenge.AuthorizationTokenHash).HasMaxLength(64).IsUnicode(false);
            entity.HasIndex(challenge => challenge.AuthorizationTokenHash).IsUnique()
                .HasFilter("[AuthorizationTokenHash] IS NOT NULL");
            entity.Property(challenge => challenge.Version).IsConcurrencyToken();
            entity.HasOne(challenge => challenge.User).WithOne()
                .HasForeignKey<PasswordResetChallenge>(challenge => challenge.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<RefreshToken>(entity =>
        {
            entity.ToTable("RefreshTokens");
            entity.HasKey(token => token.Id);
            entity.Property(token => token.TokenHash).HasMaxLength(64).IsUnicode(false).IsRequired();
            entity.Property(token => token.ReplacedByTokenHash).HasMaxLength(64).IsUnicode(false);
            entity.HasIndex(token => token.TokenHash).IsUnique();
            entity.HasOne(token => token.User).WithMany()
                .HasForeignKey(token => token.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
