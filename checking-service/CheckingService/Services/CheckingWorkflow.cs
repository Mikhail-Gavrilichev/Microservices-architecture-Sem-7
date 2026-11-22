using System.Data;
using CheckingService.Data;
using CheckingService.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SkiaSharp;

namespace CheckingService.Services;

public class BusinessException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

public class CheckingWorkflow(AppDbContext db, IWebHostEnvironment environment, HttpClient forms)
{
    private static BusinessException Bad(string message) => new(400, message);
    private static BusinessException Missing(string name) => new(404, $"{name} не найден(а).");
    private static BusinessException Conflict(string message) => new(409, message);
    private string PhotoDirectory => Path.Combine(environment.ContentRootPath, "photos");
    private static bool ValidImage(byte[] bytes, string extension)
    {
        using var codec = SKCodec.Create(new MemoryStream(bytes));
        if (codec == null || codec.EncodedFormat != (extension == ".png" ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg))
            return false;
        using var bitmap = SKBitmap.Decode(bytes);
        return bitmap != null && bitmap.Width > 0 && bitmap.Height > 0;
    }

    public static object SubmissionView(Submission s) => new
    {
        s.Id, s.TeamId, s.GameId, s.FormId, s.TaskId, s.Answer, s.PhotoPath,
        s.PhotoFormId, s.TaskCondition, s.Status, s.CreatedAt
    };


    public static object JudgeView(CheckRequest c) => new
    {
        c.Id, c.SubmissionId, c.JudgeId, c.Status, c.CreatedAt, c.AssignedAt, c.CompletedAt,
        c.Submission.GameName, c.Submission.GameId, c.Submission.FormId, c.Submission.TaskId,
        c.Submission.TaskCondition, c.Submission.Answer, c.Submission.CorrectAnswer,
        PhotoUrl = c.Submission.PhotoPath == null ? null : $"/api/checks/{c.Id}/photo"
    };

    public record IssuedForm(int FormId, int GameId, string GameName, string TeamId, int TaskId, string Condition);
    private record TaskReference(string CorrectAnswer, string Condition, int Points);

    private async Task<T> ReadFormsApi<T>(string path) where T : class
    {
        try
        {
            return await forms.GetFromJsonAsync<T>(path) ?? throw new BusinessException(502, "Пустой ответ сервиса форм.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        { throw new BusinessException(502, "Не удалось получить данные из сервиса форм."); }
    }

    public Task<IssuedForm[]> IssuedForms(int? id = null) =>
        ReadFormsApi<IssuedForm[]>(id.HasValue ? $"/api/forms/issued?formId={id}" : "/api/forms/issued");

    public async Task<int> TaskPointsForTask(int taskId)
    {
        var task = await ReadFormsApi<TaskReference>($"/api/tasks/{taskId}");
        if (task.Points is < 1 or > 10000)
            throw new BusinessException(502, "Сервис форм вернул некорректную стоимость задачи.");
        return task.Points;
    }

    public async Task<Submission> Submit(SubmitRequest input)
    {
        if (string.IsNullOrWhiteSpace(input.TeamId) || string.IsNullOrWhiteSpace(input.Answer))
            throw Bad("TeamId и ответ обязательны.");
        var form = (await IssuedForms(input.FormId)).SingleOrDefault();
        if (form == null || form.GameId != input.GameId || form.TaskId != input.TaskId || form.TeamId != input.TeamId.Trim())
            throw Bad("Форма не выдана указанной команде, игре или задаче.");
        if (await db.Submissions.AnyAsync(s => s.FormId == input.FormId && s.GameName != null))
            throw Conflict("Решение по этой форме уже создано. Используйте существующее решение.");
        var task = await ReadFormsApi<TaskReference>($"/api/tasks/{form.TaskId}");
        if (task.Points is < 1 or > 10000)
            throw new BusinessException(502, "Сервис форм вернул некорректную стоимость задачи.");
        var submission = new Submission
        {
            TeamId = form.TeamId, GameName = form.GameName, GameId = form.GameId, FormId = input.FormId, TaskId = input.TaskId,
            Answer = input.Answer.Trim(), TaskCondition = task.Condition, CorrectAnswer = task.CorrectAnswer,
            TaskPoints = task.Points, TaskPointsCaptured = true
        };
        db.Submissions.Add(submission);
        await db.SaveChangesAsync();
        return submission;
    }

    private Task<Submission?> LockSubmission(int id) =>
        db.Submissions.FromSqlInterpolated($"SELECT * FROM \"Submissions\" WHERE \"Id\" = {id} FOR UPDATE").SingleOrDefaultAsync();

    public async Task<Submission> UploadPhoto(int id, UploadPhotoRequest input)
    {
        Submission submission;
        string? previous;
        string newPath;
        await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            submission = await LockSubmission(id) ?? throw Missing("Решение");
            if (submission.Status is not (SubmissionStatus.Created or SubmissionStatus.PhotoInvalid or SubmissionStatus.PhotoAttached))
                throw Conflict("Фотографию можно заменить только до принятия решения на проверку.");
            if (input.PhotoFormId != submission.FormId)
            {
                submission.Status = SubmissionStatus.PhotoInvalid;
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                throw Bad("Указанный на фотографии FormId не соответствует форме решения.");
            }
            var file = input.File ?? throw Bad("Передайте файл фотографии.");
            if (file.Length is < 1 or > 8_000_000)
            {
                submission.Status = SubmissionStatus.PhotoInvalid;
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                throw Bad("Размер фотографии должен быть от 1 байта до 8 МБ.");
            }
            var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (extension is not (".jpg" or ".jpeg" or ".png"))
            {
                submission.Status = SubmissionStatus.PhotoInvalid;
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                throw Bad("Допустимы только JPEG и PNG.");
            }

            // Декодируем всё изображение, не доверяя имени файла и Content-Type клиента.
            await using var source = file.OpenReadStream();
            using var buffer = new MemoryStream();
            await source.CopyToAsync(buffer);
            var bytes = buffer.ToArray();
            try
            {
                if (!ValidImage(bytes, extension))
                    throw Bad("Файл повреждён или его формат не совпадает с расширением JPEG/PNG.");
            }
            catch (BusinessException)
            {
                submission.Status = SubmissionStatus.PhotoInvalid;
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                submission.Status = SubmissionStatus.PhotoInvalid;
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                throw Bad("Фотографию не удалось открыть как изображение JPEG/PNG.");
            }

            Directory.CreateDirectory(PhotoDirectory);
            var filename = $"{Guid.NewGuid():N}{extension}";
            newPath = Path.Combine(PhotoDirectory, filename);
            previous = submission.PhotoPath;
            try
            {
                await File.WriteAllBytesAsync(newPath, bytes);
                submission.PhotoPath = filename; // GUID-файл одновременно служит идентификатором версии фото.
                submission.PhotoFormId = input.PhotoFormId;
                submission.Status = SubmissionStatus.PhotoAttached;
                await db.SaveChangesAsync();
                await tx.CommitAsync();
            }
            catch
            {
                try { if (File.Exists(newPath)) File.Delete(newPath); } catch { /* не скрываем исходную ошибку */ }
                throw;
            }
        }
        if (previous != null && previous != submission.PhotoPath)
        {
            try { File.Delete(Path.Combine(PhotoDirectory, previous)); } catch { /* новый файл уже сохранён */ }
        }
        return submission;
    }

    public async Task<Submission> ValidatePhoto(int id, ValidatePhotoRequest input)
    {
        Submission submission;
        await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            submission = await LockSubmission(id) ?? throw Missing("Решение");
            if (submission.Status != SubmissionStatus.PhotoAttached) throw Conflict("Сначала прикрепите фотографию.");
            if (string.IsNullOrWhiteSpace(input.PhotoVersion)
                || !string.Equals(input.PhotoVersion, submission.PhotoPath, StringComparison.Ordinal))
                throw Conflict("Фото уже изменилось. Обновите список и подтвердите актуальную версию.");

            var path = submission.PhotoPath == null ? null : Path.Combine(PhotoDirectory, submission.PhotoPath);
            var fileExists = path != null && File.Exists(path);
            var matchesForm = submission.PhotoFormId == submission.FormId;
            if (!fileExists || !matchesForm || string.IsNullOrWhiteSpace(submission.Answer)
                || input.IsPhotoReadable != true || input.IsAnswerVisible != true)
            {
                submission.Status = SubmissionStatus.PhotoInvalid;
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                throw Bad("Фото отклонено: проверьте файл, FormId, ответ, читаемость и видимость ответа. Исправьте и отправьте повторно.");
            }
            // Проверяем именно версию PhotoPath, зафиксированную блокировкой строки.
            bool valid;
            try { valid = ValidImage(await File.ReadAllBytesAsync(path!), Path.GetExtension(path!).ToLowerInvariant()); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { valid = false; }
            if (!valid)
            {
                submission.Status = SubmissionStatus.PhotoInvalid;
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                throw Bad("Сохранённая фотография повреждена. Отправьте новое изображение.");
            }
            submission.Status = SubmissionStatus.AcceptedForChecking;
            db.CheckRequests.Add(new CheckRequest { SubmissionId = id });
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }
        await Dispatch();
        return submission;
    }

    public async Task<Submission> Resubmit(int id, ResubmitRequest input)
    {
        Submission submission;
        string? previous;
        await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            submission = await LockSubmission(id) ?? throw Missing("Решение");
            if (submission.Status != SubmissionStatus.PhotoInvalid) throw Conflict("Повторная отправка возможна только после отклонения фото.");
            if (string.IsNullOrWhiteSpace(input.Answer)) throw Bad("Ответ не может быть пустым.");
            previous = submission.PhotoPath;
            submission.Answer = input.Answer.Trim(); submission.PhotoPath = null; submission.PhotoFormId = null; submission.Status = SubmissionStatus.Created;
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }
        if (previous != null)
        {
            try { File.Delete(Path.Combine(PhotoDirectory, previous)); } catch { /* устаревший файл можно удалить позднее */ }
        }
        return submission;
    }

    public async Task<CheckRequest> CreateCheck(int submissionId)
    {
        var submission = await db.Submissions.FindAsync(submissionId) ?? throw Missing("Решение");
        if (submission.Status != SubmissionStatus.AcceptedForChecking) throw Conflict("Проверка создаётся только после подтверждения фотографии.");
        var existing = await db.CheckRequests.FirstOrDefaultAsync(c => c.SubmissionId == submissionId);
        if (existing != null) return existing; // Идемпотентно: проверка уже создана при подтверждении фото.

        CheckRequest check;
        await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            check = new CheckRequest { SubmissionId = submissionId };
            db.CheckRequests.Add(check);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }
        await Dispatch();
        return check;
    }

    public async Task<Judge> CreateJudge(CreateJudgeRequest input)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) throw Bad("Имя члена жюри обязательно.");
        if (!Enum.IsDefined(input.Role)) throw Bad("Неизвестная роль жюри.");
        Judge judge;
        await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            judge = new Judge { Name = input.Name.Trim(), Role = input.Role, IsAvailable = input.IsAvailable };
            db.Judges.Add(judge);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }
        await Dispatch();
        return judge;
    }

    private async Task Dispatch()
    {
        // Конкурирующие диспетчеры пересчитывают очередь после кратких уникальных/serialization conflicts.
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await DispatchOnce();
                return;
            }
            catch (Exception ex) when (attempt < 4 && IsRetryableDatabaseConflict(ex))
            {
                await Task.Delay(20 * (attempt + 1));
            }
        }
    }

    private async Task DispatchOnce()
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        var judges = await db.Judges.AsNoTracking().Where(j => j.IsAvailable).OrderBy(j => j.Id)
            .Select(j => new { j.Id, j.Role }).ToListAsync();
        var busy = (await db.CheckRequests.AsNoTracking().Where(c => c.JudgeId != null &&
            (c.Status == CheckStatus.Assigned || c.Status == CheckStatus.Accepted || c.Status == CheckStatus.Escalated))
            .Select(c => c.JudgeId!.Value).ToListAsync()).ToHashSet();
        var waiting = await db.CheckRequests.AsNoTracking().Where(c => c.Status == CheckStatus.Queued ||
            (c.Status == CheckStatus.Escalated && c.JudgeId == null))
            .OrderBy(c => c.Status == CheckStatus.Escalated ? 0 : 1).ThenBy(c => c.CreatedAt).ThenBy(c => c.Id)
            .Select(c => new { c.Id, c.Status }).ToListAsync();

        foreach (var work in waiting)
        {
            var role = work.Status == CheckStatus.Escalated ? JudgeRole.SeniorJudge : JudgeRole.Judge;
            foreach (var candidate in judges.Where(j => j.Role == role && !busy.Contains(j.Id)))
            {
                // Синхронизируем назначение и изменение доступности через короткую блокировку выбранного судьи.
                var judge = await LockJudge(candidate.Id);
                if (judge == null || !judge.IsAvailable || judge.Role != role)
                {
                    busy.Add(candidate.Id);
                    continue;
                }
                if (await db.CheckRequests.AsNoTracking().AnyAsync(c => c.JudgeId == judge.Id &&
                    (c.Status == CheckStatus.Assigned || c.Status == CheckStatus.Accepted || c.Status == CheckStatus.Escalated)))
                {
                    busy.Add(judge.Id);
                    continue;
                }

                var assignedAt = DateTime.UtcNow;
                var affected = await db.CheckRequests.Where(c => c.Id == work.Id &&
                    ((work.Status == CheckStatus.Queued && c.Status == CheckStatus.Queued && c.JudgeId == null)
                     || (work.Status == CheckStatus.Escalated && c.Status == CheckStatus.Escalated && c.JudgeId == null)))
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(c => c.JudgeId, judge.Id)
                        .SetProperty(c => c.AssignedAt, assignedAt)
                        .SetProperty(c => c.Status, c => c.Status == CheckStatus.Queued ? CheckStatus.Assigned : c.Status));
                if (affected == 1)
                {
                    busy.Add(judge.Id);
                    break;
                }
            }
        }
        await tx.CommitAsync();
    }

    private static bool IsRetryableDatabaseConflict(Exception exception)
    {
        for (var current = exception; current != null; current = current.InnerException!)
        {
            if (current is PostgresException postgres && postgres.SqlState is "40001" or "23505" or "40P01")
                return true;
            if (current.InnerException == null) break;
        }
        return false;
    }

    private Task<Judge?> LockJudge(int id) =>
        db.Judges.FromSqlInterpolated($"SELECT * FROM \"Judges\" WHERE \"Id\" = {id} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync();

    private async Task<Judge> AvailableJudge(int id, bool seniorOnly)
    {
        var judge = await LockJudge(id) ?? throw Missing("Член жюри");
        if (!judge.IsAvailable) throw Conflict("Член жюри недоступен.");
        if (!seniorOnly && judge.Role != JudgeRole.Judge) throw Conflict("Первичная проверка назначается только обычному жюри.");
        if (seniorOnly && judge.Role != JudgeRole.SeniorJudge) throw Conflict("Переданную работу может принять только старший член жюри.");
        if (await db.CheckRequests.AnyAsync(c => c.JudgeId == id &&
            (c.Status == CheckStatus.Assigned || c.Status == CheckStatus.Accepted || c.Status == CheckStatus.Escalated)))
            throw Conflict("У члена жюри уже есть активная проверка.");
        return judge;
    }

    public async Task<Judge> SetJudgeAvailability(int id, bool isAvailable)
    {
        Judge judge;
        await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            _ = await LockJudge(id) ?? throw Missing("Член жюри");
            judge = await db.Judges.FindAsync(id) ?? throw Missing("Член жюри");
            judge.IsAvailable = isAvailable;
            if (!isAvailable)
            {
                var active = await db.CheckRequests.Where(c => c.JudgeId == id &&
                    (c.Status == CheckStatus.Assigned || c.Status == CheckStatus.Accepted || c.Status == CheckStatus.Escalated))
                    .ToListAsync();
                foreach (var check in active)
                {
                    check.JudgeId = null;
                    check.AssignedAt = null;
                    check.Status = judge.Role == JudgeRole.SeniorJudge ? CheckStatus.Escalated : CheckStatus.Queued;
                }
            }
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }
        await Dispatch();
        return judge;
    }

    public async Task<CheckRequest> Assign(int id, int judgeId)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var check = await db.CheckRequests.FindAsync(id) ?? throw Missing("Запрос на проверку");
        if (check.Status != CheckStatus.Queued && !(check.Status == CheckStatus.Escalated && check.JudgeId == null))
            throw Conflict("Назначать можно только ожидающую или переданную старшему работу.");
        await AvailableJudge(judgeId, check.Status == CheckStatus.Escalated);
        check.JudgeId = judgeId; check.AssignedAt = DateTime.UtcNow;
        if (check.Status == CheckStatus.Queued) check.Status = CheckStatus.Assigned;
        await db.SaveChangesAsync(); await tx.CommitAsync();
        return check;
    }

    private async Task<CheckRequest> Owned(int id, int judgeId)
    {
        var judge = await LockJudge(judgeId) ?? throw Missing("Член жюри");
        if (!judge.IsAvailable) throw Conflict("Член жюри недоступен.");
        var check = await db.CheckRequests.FindAsync(id) ?? throw Missing("Запрос на проверку");
        if (check.JudgeId != judgeId) throw Conflict("Работа назначена другому члену жюри.");
        return check;
    }

    public async Task<CheckRequest> Accept(int id, int judgeId)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        var check = await Owned(id, judgeId);
        if (check.Status != CheckStatus.Assigned && check.Status != CheckStatus.Escalated)
            throw Conflict("Принять можно только назначенную работу.");
        check.Status = CheckStatus.Accepted;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return check;
    }

    public async Task<CheckRequest> Decline(int id, int judgeId)
    {
        CheckRequest check;
        await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            check = await Owned(id, judgeId);
            if (check.Status != CheckStatus.Assigned) throw Conflict("Отказаться можно только от назначенной работы до её принятия.");
            // После отказа работа становится Escalated и назначается свободному старшему.
            check.Status = CheckStatus.Escalated;
            check.JudgeId = null; check.AssignedAt = null;
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }
        await Dispatch();
        return check;
    }

    public async Task<CheckRequest> Escalate(int id, int? seniorId)
    {
        CheckRequest check;
        var shouldDispatch = !seniorId.HasValue;
        await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            check = await db.CheckRequests.FindAsync(id) ?? throw Missing("Запрос на проверку");
            if (check.Status != CheckStatus.Escalated || check.JudgeId != null)
                throw Conflict("Эскалация доступна только для переданной работы, ещё не назначенной старшему.");
            if (seniorId.HasValue)
            {
                await AvailableJudge(seniorId.Value, true);
                check.JudgeId = seniorId.Value; check.AssignedAt = DateTime.UtcNow;
                await db.SaveChangesAsync();
            }
            await tx.CommitAsync();
        }
        if (shouldDispatch) await Dispatch();
        return check;
    }

    public async Task<CheckResult> Complete(int id, CompleteRequest input)
    {
        CheckResult result;
        // Сначала атомарно фиксируем решение. Очередь назначается уже после commit,
        // поэтому независимые завершения не сериализуются на чтении всей очереди.
        await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            var check = await Owned(id, input.JudgeId);
            if (check.Status != CheckStatus.Accepted) throw Conflict("Завершить можно только принятую работу; повторная правка результата запрещена.");
            if (await db.CheckResults.AnyAsync(r => r.CheckRequestId == id)) throw Conflict("Результат уже записан.");
            var submission = await db.Submissions.FindAsync(check.SubmissionId) ?? throw Missing("Решение");
            // Решения, созданные до сохранения цены, получают её из сервиса форм один раз.
            if (!submission.TaskPointsCaptured)
            {
                submission.TaskPoints = await TaskPointsForTask(submission.TaskId);
                submission.TaskPointsCaptured = true;
            }
            if (submission.TaskPoints is < 1 or > 10000) throw Conflict("В снимке задачи указана некорректная стоимость.");
            result = new CheckResult
            {
                CheckRequestId = id,
                IsCorrect = input.IsCorrect,
                PointsAwarded = input.IsCorrect ? submission.TaskPoints : 0,
                Comment = input.Comment?.Trim() ?? ""
            };
            db.CheckResults.Add(result);
            check.Status = CheckStatus.Completed; check.CompletedAt = DateTime.UtcNow;
            submission.Status = SubmissionStatus.Completed;
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }
        await Dispatch();
        return result;
    }

    public async Task<string> PhotoPathForCheck(int id)
    {
        var filename = await db.CheckRequests.Where(c => c.Id == id).Select(c => c.Submission.PhotoPath).FirstOrDefaultAsync();
        if (filename == null) throw Missing("Фотография или проверка");
        var path = Path.Combine(PhotoDirectory, Path.GetFileName(filename));
        if (!File.Exists(path)) throw Missing("Фотография");
        return path;
    }
}
