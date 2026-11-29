using CodyPlus.DAL.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace CodyPlus.DAL.Data;

public class ApplicationDbContext : IdentityDbContext<ApplicationUser>
{
    public DbSet<UserAchievement> UserAchievements => Set<UserAchievement>();
    public DbSet<UserLoginDay> UserLoginDays => Set<UserLoginDay>();
    public DbSet<PuzzleQuestion> PuzzleQuestions => Set<PuzzleQuestion>();
    public DbSet<PuzzleCodeBlock> PuzzleCodeBlocks => Set<PuzzleCodeBlock>();
    public DbSet<UserPuzzleQuestionProgress> UserPuzzleQuestionProgresses => Set<UserPuzzleQuestionProgress>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<PasswordResetChallenge> PasswordResetChallenges => Set<PasswordResetChallenge>();
    public DbSet<Stage> Stages => Set<Stage>();
    public DbSet<Activity> Activities => Set<Activity>();
    public DbSet<UserActivityProgress> UserActivityProgresses => Set<UserActivityProgress>();
    public DbSet<UserLessonVideoProgress> UserLessonVideoProgresses => Set<UserLessonVideoProgress>();
    public DbSet<CodingChallenge> CodingChallenges => Set<CodingChallenge>();
    public DbSet<CodingChallengeTestCase> CodingChallengeTestCases => Set<CodingChallengeTestCase>();
    public DbSet<CodingChallengeHint> CodingChallengeHints => Set<CodingChallengeHint>();

    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
        : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<UserAchievement>(entity =>
        {
            entity.ToTable("UserAchievements", table => table.HasCheckConstraint("CK_UserAchievements_Code", "[Code] BETWEEN 1 AND 6"));
            entity.Property(row => row.UserId).HasMaxLength(450).IsRequired();
            entity.HasIndex(row => new { row.UserId, row.Code }).IsUnique();
            entity.HasOne(row => row.User).WithMany().HasForeignKey(row => row.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<UserLoginDay>(entity =>
        {
            entity.ToTable("UserLoginDays");
            entity.Property(row => row.UserId).HasMaxLength(450).IsRequired();
            entity.HasIndex(row => new { row.UserId, row.Date }).IsUnique();
            entity.HasOne(row => row.User).WithMany().HasForeignKey(row => row.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<PuzzleQuestion>(entity =>
        {
            entity.ToTable("PuzzleQuestions");
            entity.Property(question => question.SourceId).HasMaxLength(100).IsRequired();
            entity.Property(question => question.Title).HasMaxLength(500).IsRequired();
            entity.HasIndex(question => new { question.ActivityId, question.Order }).IsUnique();
            entity.HasIndex(question => new { question.ActivityId, question.SourceId }).IsUnique();
            entity.HasOne(question => question.Activity).WithMany()
                .HasForeignKey(question => question.ActivityId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<PuzzleCodeBlock>(entity =>
        {
            entity.ToTable("PuzzleCodeBlocks");
            entity.Property(block => block.Id).ValueGeneratedNever();
            entity.Property(block => block.SourceId).HasMaxLength(100).IsRequired();
            entity.Property(block => block.Code).HasMaxLength(10000).IsRequired();
            entity.HasIndex(block => new { block.PuzzleQuestionId, block.CorrectOrder }).IsUnique();
            entity.HasIndex(block => new { block.PuzzleQuestionId, block.SourceId }).IsUnique();
            entity.HasOne(block => block.PuzzleQuestion).WithMany(question => question.Blocks)
                .HasForeignKey(block => block.PuzzleQuestionId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<UserPuzzleQuestionProgress>(entity =>
        {
            entity.ToTable("UserPuzzleQuestionProgresses");
            entity.HasIndex(progress => new { progress.UserId, progress.PuzzleQuestionId }).IsUnique();
            entity.HasOne(progress => progress.User).WithMany()
                .HasForeignKey(progress => progress.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(progress => progress.PuzzleQuestion).WithMany()
                .HasForeignKey(progress => progress.PuzzleQuestionId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Stage>(entity =>
        {
            entity.ToTable("Stages");
            entity.HasKey(stage => stage.Id);
            entity.HasIndex(stage => stage.Order).IsUnique();
        });

        builder.Entity<Activity>(entity =>
        {
            entity.ToTable("Activities", table =>
            {
                table.HasCheckConstraint("CK_Activities_Type", "[Type] IN (1, 2, 3, 4, 5)");
                table.HasCheckConstraint("CK_Activities_XpReward", "[XpReward] >= 0");
            });
            entity.HasKey(activity => activity.Id);
            entity.HasIndex(activity => new { activity.StageId, activity.Order }).IsUnique();
            entity.HasOne(activity => activity.Stage).WithMany(stage => stage.Activities)
                .HasForeignKey(activity => activity.StageId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<UserActivityProgress>(entity =>
        {
            entity.ToTable("UserActivityProgresses");
            entity.HasKey(progress => progress.Id);
            entity.HasIndex(progress => new { progress.UserId, progress.ActivityId }).IsUnique();
            entity.HasOne(progress => progress.User).WithMany()
                .HasForeignKey(progress => progress.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(progress => progress.Activity).WithMany()
                .HasForeignKey(progress => progress.ActivityId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<UserLessonVideoProgress>(entity =>
        {
            entity.ToTable("UserLessonVideoProgresses");
            entity.HasKey(row => row.Id);
            entity.Property(row => row.UserId).HasMaxLength(450).IsRequired();
            entity.Property(row => row.YouTubeVideoId).HasMaxLength(11).IsRequired();
            entity.Property(row => row.WatchedRangesJson).IsRequired();
            entity.Property(row => row.RowVersion).IsRowVersion();
            entity.HasIndex(row => new { row.UserId, row.ActivityId }).IsUnique();
            entity.HasOne(row => row.User).WithMany().HasForeignKey(row => row.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(row => row.Activity).WithMany().HasForeignKey(row => row.ActivityId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<CodingChallenge>(entity =>
        {
            entity.ToTable("CodingChallenges");
            entity.HasKey(challenge => challenge.Id);
            entity.Property(challenge => challenge.Topic).HasMaxLength(200).IsRequired();
            entity.Property(challenge => challenge.ProblemStatement).HasMaxLength(12000).IsRequired();
            entity.Property(challenge => challenge.StarterCode).HasMaxLength(20000);
            entity.HasIndex(challenge => challenge.ActivityId).IsUnique();
            entity.HasOne(challenge => challenge.Activity).WithOne()
                .HasForeignKey<CodingChallenge>(challenge => challenge.ActivityId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<CodingChallengeTestCase>(entity =>
        {
            entity.ToTable("CodingChallengeTestCases", table =>
                table.HasCheckConstraint("CK_CodingChallengeTestCases_Order", "[Order] > 0"));
            entity.HasKey(testCase => testCase.Id);
            entity.Property(testCase => testCase.Input).HasMaxLength(10000).IsRequired();
            entity.Property(testCase => testCase.ExpectedOutput).HasMaxLength(10000).IsRequired();
            entity.HasIndex(testCase => new { testCase.CodingChallengeId, testCase.Order }).IsUnique();
            entity.HasOne(testCase => testCase.CodingChallenge).WithMany(challenge => challenge.TestCases)
                .HasForeignKey(testCase => testCase.CodingChallengeId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<CodingChallengeHint>(entity =>
        {
            entity.ToTable("CodingChallengeHints", table =>
            {
                table.HasCheckConstraint("CK_CodingChallengeHints_HintNumber", "[HintNumber] BETWEEN 1 AND 3");
                table.HasCheckConstraint("CK_CodingChallengeHints_Status", "[Status] IN (1, 2)");
                table.HasCheckConstraint("CK_CodingChallengeHints_Content", "([Status] = 1 AND [HintText] IS NULL AND [GeneratedAt] IS NULL) OR ([Status] = 2 AND [HintText] IS NOT NULL AND [GeneratedAt] IS NOT NULL)");
            });
            entity.HasKey(hint => hint.Id);
            entity.Property(hint => hint.UserId).HasMaxLength(450).IsRequired();
            entity.Property(hint => hint.HintText).HasMaxLength(1200);
            entity.Property(hint => hint.Status).HasConversion<int>();
            entity.HasIndex(hint => new { hint.UserId, hint.ActivityId, hint.HintNumber }).IsUnique();
            entity.HasIndex(hint => new { hint.UserId, hint.ActivityId, hint.RequestId }).IsUnique();
            entity.HasIndex(hint => new { hint.UserId, hint.ActivityId, hint.Status })
                .IsUnique().HasFilter("[Status] = 1");
            entity.Property(hint => hint.ReservationId).IsConcurrencyToken();
            entity.HasOne(hint => hint.User).WithMany().HasForeignKey(hint => hint.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(hint => hint.Activity).WithMany().HasForeignKey(hint => hint.ActivityId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ApplicationUser>().ToTable("Users");
        builder.Entity<ApplicationUser>().Property(user => user.Bio).HasMaxLength(200);
        builder.Entity<ApplicationUser>().Property(user => user.PendingEmail).HasMaxLength(256);
        builder.Entity<ApplicationUser>().Property(user => user.IsDeactivated).HasDefaultValue(false);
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
