using FloodPulse.Entities.Models;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace FloodPulse.DataAccess.Context;

public class ApplicationDbContext : IdentityDbContext<ApplicationUser>
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options) { }

    public DbSet<Report> Reports => Set<Report>();
    public DbSet<ReportImage> ReportImages => Set<ReportImage>();
    public DbSet<EnvironmentalData> EnvironmentalData => Set<EnvironmentalData>();
    public DbSet<RiskAnalysis> RiskAnalyses => Set<RiskAnalysis>();
    public DbSet<InterventionTask> InterventionTasks => Set<InterventionTask>();
    public DbSet<ReportStatusHistory> ReportStatusHistories => Set<ReportStatusHistory>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<NotificationRead> NotificationReads => Set<NotificationRead>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        b.Entity<ApplicationUser>().Property(u => u.FullName).HasMaxLength(150);

        b.Entity<Report>(e =>
        {
            e.Property(r => r.Description).HasMaxLength(2000);
            e.Property(r => r.EventType).HasConversion<string>().HasMaxLength(30);
            e.Property(r => r.Status).HasConversion<string>().HasMaxLength(30);
            e.HasIndex(r => new { r.Status, r.CreatedAt });
            e.HasIndex(r => new { r.Latitude, r.Longitude });

            // Çoklu cascade yolu sorunlarını önlemek için kullanıcı ilişkileri Restrict.
            e.HasOne(r => r.User).WithMany(u => u.Reports)
             .HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ReportImage>(e =>
        {
            e.Property(i => i.ImagePath).HasMaxLength(300);
            e.Property(i => i.ContentType).HasMaxLength(100);
            e.HasOne(i => i.Report).WithMany(r => r.Images)
             .HasForeignKey(i => i.ReportId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<EnvironmentalData>(e =>
        {
            e.Property(x => x.CellKey).HasMaxLength(20).IsRequired();
            e.Property(x => x.Source).HasMaxLength(100);
            e.Property(x => x.Unit).HasMaxLength(20);

            // Aynı hücre + kaynak + saat için tek satır (önbellek tekrarını önler)
            e.HasIndex(x => new { x.CellKey, x.Source, x.RecordedAt }).IsUnique();
        });

        b.Entity<RiskAnalysis>(e =>
        {
            e.Property(a => a.Explanation).HasMaxLength(2000);
            e.Property(a => a.ModelVersion).HasMaxLength(50);
            e.Property(a => a.RiskLevel).HasConversion<string>().HasMaxLength(20);
            e.Property(a => a.DetailsJson);   // nvarchar(max)
            e.Property(a => a.AnalyzedByUserId).HasMaxLength(450);
            e.HasIndex(a => new { a.ReportId, a.AnalyzedAt });
            e.HasOne(a => a.Report).WithMany(r => r.RiskAnalyses)
             .HasForeignKey(a => a.ReportId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<InterventionTask>(e =>
        {
            e.Property(t => t.Title).HasMaxLength(200);
            e.Property(t => t.Description).HasMaxLength(2000);
            e.Property(t => t.ResultNote).HasMaxLength(2000);
            e.Property(t => t.Priority).HasConversion<string>().HasMaxLength(20);
            e.Property(t => t.Status).HasConversion<string>().HasMaxLength(20);
            e.HasOne(t => t.Report).WithMany(r => r.Tasks)
             .HasForeignKey(t => t.ReportId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(t => t.AssignedUser).WithMany()
             .HasForeignKey(t => t.AssignedUserId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ReportStatusHistory>(e =>
        {
            e.Property(h => h.Note).HasMaxLength(1000);
            e.Property(h => h.PreviousStatus).HasConversion<string>().HasMaxLength(30);
            e.Property(h => h.NewStatus).HasConversion<string>().HasMaxLength(30);
            e.HasOne(h => h.Report).WithMany(r => r.StatusHistory)
             .HasForeignKey(h => h.ReportId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(h => h.UpdatedByUser).WithMany()
             .HasForeignKey(h => h.UpdatedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Notification>(e =>
        {
            e.Property(n => n.Type).HasConversion<string>().HasMaxLength(30);
            e.Property(n => n.Title).HasMaxLength(200);
            e.Property(n => n.Message).HasMaxLength(500);
            e.HasIndex(n => n.CreatedAt);
            e.HasOne(n => n.Report).WithMany()
             .HasForeignKey(n => n.ReportId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<NotificationRead>(e =>
        {
            e.HasKey(r => new { r.NotificationId, r.UserId });
            e.Property(r => r.UserId).HasMaxLength(450);
            e.HasOne(r => r.Notification).WithMany()
             .HasForeignKey(r => r.NotificationId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
