using FloodPulse.Business.Common;
using FloodPulse.Business.Interfaces;
using FloodPulse.DataAccess.Context;
using FloodPulse.Entities.DTOs;
using FloodPulse.Entities.Enums;
using FloodPulse.Entities.Models;
using Microsoft.EntityFrameworkCore;

namespace FloodPulse.Business.Services;

public class ReportService : IReportService
{
    public const int MaxImages = 3;
    public const long MaxImageBytes = 5 * 1024 * 1024; // 5 MB
    public const int MinDescriptionLength = 10;
    public const int MaxDescriptionLength = 2000;

    private readonly ApplicationDbContext _db;
    private readonly IFileStorage _storage;

    public ReportService(ApplicationDbContext db, IFileStorage storage)
    {
        _db = db;
        _storage = storage;
    }

    public async Task<ServiceResult<int>> CreateAsync(CreateReportDto dto, CancellationToken ct = default)
    {
        var errors = new List<string>();
        var detectedTypes = new List<(ImageUploadDto Image, string Extension, string ContentType)>();
        Validate(dto, errors, detectedTypes);
        if (errors.Count > 0) return ServiceResult<int>.Fail(errors.ToArray());

        var savedNames = new List<string>();
        try
        {
            var report = new Report
            {
                UserId = dto.UserId,
                EventType = dto.EventType,
                Latitude = dto.Latitude,
                Longitude = dto.Longitude,
                EventDate = dto.EventDate,
                Description = dto.Description.Trim(),
                Status = ReportStatus.Pending,
                CreatedAt = DateTime.UtcNow
            };

            foreach (var (image, extension, contentType) in detectedTypes)
            {
                var stored = await _storage.SaveAsync(image.Content, extension, ct);
                savedNames.Add(stored);
                report.Images.Add(new ReportImage { ImagePath = stored, ContentType = contentType });
            }

            report.StatusHistory.Add(new ReportStatusHistory
            {
                UpdatedByUserId = dto.UserId,
                PreviousStatus = ReportStatus.Pending,
                NewStatus = ReportStatus.Pending,
                Note = "Bildirim oluşturuldu."
            });

            // Yetkililere yeni bildirim uyarısı: bildirimle aynı işlemde (SaveChanges) yazılır.
            // Mesaj yalnızca olay türünü içerir; vatandaşın kişisel bilgisi veya açıklaması yetkili bildirimine kopyalanmaz.
            _db.Notifications.Add(new Notification
            {
                Type = NotificationType.NewReport,
                Title = "Yeni bildirim",
                Message = $"{RiskCalculator.TypeLabel(dto.EventType)} bildirimi alındı.",
                Report = report,
                CreatedAt = DateTime.UtcNow
            });

            _db.Reports.Add(report);
            await _db.SaveChangesAsync(ct);
            return ServiceResult<int>.Ok(report.Id);
        }
        catch
        {
            foreach (var name in savedNames) _storage.Delete(name); // yetim dosya bırakma
            throw;
        }
    }

    public async Task<List<ReportListItemDto>> GetUserReportsAsync(string userId, CancellationToken ct = default)
    {
        return await _db.Reports.AsNoTracking()
            .Where(r => r.UserId == userId)
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => new ReportListItemDto
            {
                Id = r.Id,
                EventType = r.EventType,
                Status = r.Status,
                EventDate = r.EventDate,
                CreatedAt = r.CreatedAt,
                ImageCount = r.Images.Count
            })
            .ToListAsync(ct);
    }

    public async Task<ReportDetailDto?> GetDetailAsync(int id, string userId, bool isAuthority, CancellationToken ct = default)
    {
        // Yetkisiz erişimde de "bulunamadı" dönülür; başkasının bildiriminin varlığı sızdırılmaz.
        return await _db.Reports.AsNoTracking()
            .Where(r => r.Id == id && (isAuthority || r.UserId == userId))
            .Select(r => new ReportDetailDto
            {
                Id = r.Id,
                ReporterName = r.User.FullName,
                EventType = r.EventType,
                Status = r.Status,
                Latitude = r.Latitude,
                Longitude = r.Longitude,
                Description = r.Description,
                EventDate = r.EventDate,
                CreatedAt = r.CreatedAt,
                ImageIds = r.Images.Select(i => i.Id).ToList(),
                History = r.StatusHistory
                    .OrderBy(h => h.ChangedAt)
                    .Select(h => new StatusHistoryItemDto
                    {
                        PreviousStatus = h.PreviousStatus,
                        NewStatus = h.NewStatus,
                        ChangedAt = h.ChangedAt,
                        Note = h.Note,
                        ChangedByName = isAuthority ? h.UpdatedByUser.FullName : null
                    }).ToList()
            })
            .FirstOrDefaultAsync(ct);
    }

    public async Task<ImageFileResult?> OpenImageAsync(int imageId, string userId, bool isAuthority, CancellationToken ct = default)
    {
        var image = await _db.ReportImages.AsNoTracking()
            .Where(i => i.Id == imageId && (isAuthority || i.Report.UserId == userId))
            .Select(i => new { i.ImagePath, i.ContentType })
            .FirstOrDefaultAsync(ct);

        if (image is null) return null;
        var stream = _storage.OpenRead(image.ImagePath);
        return stream is null ? null : new ImageFileResult { Content = stream, ContentType = image.ContentType };
    }

    // ---------------- Doğrulama ----------------

    private static void Validate(
        CreateReportDto dto,
        List<string> errors,
        List<(ImageUploadDto, string, string)> detected)
    {
        if (string.IsNullOrWhiteSpace(dto.UserId)) errors.Add("Kullanıcı bilgisi bulunamadı.");

        if (!Enum.IsDefined(typeof(EventType), dto.EventType)) errors.Add("Geçersiz olay türü.");

        if (double.IsNaN(dto.Latitude) || dto.Latitude is < -90 or > 90 ||
            double.IsNaN(dto.Longitude) || dto.Longitude is < -180 or > 180)
            errors.Add("Geçersiz konum. Lütfen haritadan bir konum seçin.");

        if (dto.EventDate > DateTime.Now.AddMinutes(5)) errors.Add("Olay zamanı gelecekte olamaz.");
        if (dto.EventDate < DateTime.Now.AddYears(-1)) errors.Add("Olay zamanı bir yıldan eski olamaz.");

        var desc = dto.Description?.Trim() ?? string.Empty;
        if (desc.Length < MinDescriptionLength) errors.Add($"Açıklama en az {MinDescriptionLength} karakter olmalıdır.");
        if (desc.Length > MaxDescriptionLength) errors.Add($"Açıklama en fazla {MaxDescriptionLength} karakter olabilir.");

        if (dto.Images.Count > MaxImages) errors.Add($"En fazla {MaxImages} fotoğraf yükleyebilirsiniz.");

        foreach (var image in dto.Images.Take(MaxImages))
        {
            if (image.Length <= 0) { errors.Add($"'{SafeName(image)}' boş bir dosya."); continue; }
            if (image.Length > MaxImageBytes) { errors.Add($"'{SafeName(image)}' 5 MB sınırını aşıyor."); continue; }

            // İstemcinin bildirdiği MIME/uzantıya güvenilmez; dosyanın gerçek başlığına (magic bytes) bakılır.
            var type = DetectImageType(image.Content);
            if (type is null) { errors.Add($"'{SafeName(image)}' desteklenen bir görsel değil (JPG, PNG, WEBP)."); continue; }

            detected.Add((image, type.Value.Extension, type.Value.ContentType));
        }
    }

    private static string SafeName(ImageUploadDto image) => Path.GetFileName(image.FileName);

    private static (string Extension, string ContentType)? DetectImageType(Stream stream)
    {
        if (!stream.CanRead || !stream.CanSeek) return null;

        Span<byte> header = stackalloc byte[12];
        stream.Position = 0;
        var read = stream.Read(header);
        stream.Position = 0;
        if (read < 12) return null;

        if (header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
            return (".jpg", "image/jpeg");

        if (header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47 &&
            header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A)
            return (".png", "image/png");

        if (header[0] == 'R' && header[1] == 'I' && header[2] == 'F' && header[3] == 'F' &&
            header[8] == 'W' && header[9] == 'E' && header[10] == 'B' && header[11] == 'P')
            return (".webp", "image/webp");

        return null;
    }
}
