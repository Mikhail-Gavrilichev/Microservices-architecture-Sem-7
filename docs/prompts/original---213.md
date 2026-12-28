Напиши промт для этой задачи: добавить таймер, который через 10 минут отберёт у проверяющего работу (предварительно выведет предупреждение, которое позволит отложить таймер), если он её не проверяет.


Ниже промт для реализации автоматического освобождения работы через 10 минут без вмешательства в существующую логику назначения и проверки. Важный момент: таймер должен контролироваться сервером, а не только браузером, иначе он будет работать некорректно при закрытии вкладки, потере соединения или нескольких репликах сервиса.

# Задача: автоматическое освобождение работы, если проверяющий не приступил к проверке в течение 10 минут

Нужно доработать существующий процесс назначения работ проверяющим в микросервисе «Вердикт» (`checking-service`).

**Цель:** если проверяющий получил работу, но не приступил к её проверке в течение 10 минут, работа должна автоматически освободиться и стать доступной для назначения другому проверяющему. Перед освобождением необходимо предупредить проверяющего и дать ему возможность продлить время.

## 1. Сначала изучи текущую реализацию

До внесения изменений найди и проверь:

- как назначаются работы проверяющим;
- где и как хранится информация о назначении;
- как определяется, что проверяющий приступил к проверке;
- какие действия проверяющего означают фактическое начало проверки;
- как работа снимается с проверяющего и возвращается в очередь;
- как обновляется активный список работ в `checking-service/frontend/checking.js`;
- как работает `CheckDispatcher` и предусмотрено ли восстановление назначений после перезапуска;
- какие механизмы блокировок и защиты от конкурентных операций уже существуют.

Не предполагай, что назначение и начало проверки — одно и то же. Определи по фактическому коду, какое событие достоверно означает начало проверки. Простое открытие страницы или получение работы из API не должно автоматически считаться началом проверки, если это не соответствует текущему процессу.

## 2. Логика таймера

После назначения работы проверяющему запускается отсчёт 10 минут.

Если за это время проверяющий не начал проверку:

1. За некоторое время до истечения срока показать предупреждение в интерфейсе проверяющего.
2. В предупреждении указать, что работа будет автоматически снята через оставшееся время.
3. Предоставить действие «Продлить время».
4. При нажатии на него продлить срок ещё на 10 минут и начать новый отсчёт.
5. Если проверяющий не продлил время и не приступил к проверке, автоматически снять назначение.
6. Освободившаяся работа должна снова стать доступной для распределения.

Предупреждение показывать один раз для каждого периода ожидания. После продления допускается новое предупреждение перед окончанием продлённого срока.

Продление должно быть доступно только тому проверяющему, которому в данный момент назначена работа.

**Важно:** если проверяющий уже начал проверку, таймер автоматического освобождения должен перестать действовать. Работа не должна сниматься с него во время активной проверки.

## 3. Серверная реализация

Таймер должен быть реализован с учётом серверного времени и состояния в базе данных.

Не реализовывай освобождение исключительно через `setTimeout` или другой браузерный таймер: закрытие вкладки, отключение сети или перезапуск сервиса не должны нарушать корректность процесса.

Предпочтительно использовать минимальное расширение существующей модели назначения:

- время назначения или дедлайн;
- состояние, позволяющее отличить ожидание начала проверки от активной проверки;
- время продления, если оно необходимо для корректной реализации.

Не добавляй поля, если существующая модель уже позволяет надёжно определить эти состояния.

Автоматическое освобождение должно выполняться серверным механизмом, совместимым с текущей архитектурой проекта. Он должен корректно работать после перезапуска приложения и при нескольких репликах `checking-service`.

При освобождении обязательно проверять актуальность назначения: нельзя снять работу, если за время ожидания она уже была переназначена, продлена или взята в проверку.

Используй транзакции и существующие механизмы блокировок. Операция освобождения должна быть атомарной и безопасной при одновременной работе нескольких экземпляров сервиса.

## 4. Интерфейс проверяющего

В `checking-service/frontend/checking.js` реализуй:

- отображение оставшегося времени до автоматического освобождения;
- предупреждение перед окончанием срока;
- кнопку «Продлить время»;
- актуальное обновление состояния после продления;
- корректное удаление работы из активного списка после её освобождения;
- корректное обновление интерфейса, если работу освободил сервер или назначил другому проверяющему.

Не допускай ситуации, когда устаревший ответ асинхронного запроса возвращает в интерфейс уже освобождённую работу.

Если проверяющий закрыл страницу и вернулся позже, интерфейс должен получить актуальный серверный статус, а не восстанавливать таймер только из локального состояния браузера.

## 5. Конкурентность и пограничные случаи

Обязательно учти следующие ситуации:

- проверяющий нажимает «Продлить время» одновременно с автоматическим освобождением;
- проверяющий начинает проверку непосредственно перед окончанием срока;
- работа переназначается другому проверяющему;
- несколько экземпляров сервиса одновременно пытаются освободить одну работу;
- проверяющий отключается от сети;
- проверяющий закрывает браузер;
- сервис перезапускается во время ожидания;
- повторно поступает запрос на продление;
- проверяющий пытается продлить уже освобождённую работу;
- проверяющий пытается начать проверку работы, которая уже переназначена.

Во всех случаях должно сохраняться единственное актуальное назначение. Запоздалые запросы не должны изменять состояние нового назначения.

## 6. Тесты

Добавь автоматические тесты на реальные сценарии:

1. После назначения создаётся срок ожидания в 10 минут.
2. До истечения срока работа остаётся назначенной.
3. Перед окончанием срока проверяющий получает возможность продлить время.
4. Успешное продление сдвигает дедлайн ещё на 10 минут.
5. После продления старый дедлайн больше не может освободить работу.
6. Если проверяющий не приступил к проверке и не продлил время, назначение снимается.
7. Если проверка началась до истечения срока, автоматическое освобождение не происходит.
8. Продление и автоматическое освобождение одновременно не приводят к некорректному состоянию.
9. Старый таймер не снимает работу после её переназначения.
10. Несколько экземпляров сервиса не освобождают и не переназначают одну работу некорректно.
11. После перезапуска сервиса просроченное назначение корректно обрабатывается.
12. После освобождения работа исчезает из активного списка прежнего проверяющего и снова доступна для назначения.
13. Нельзя продлить или начать проверку работы, которая уже не назначена этому проверяющему.

Конкурентные тесты выполняй на PostgreSQL, если для проверки необходимы реальные транзакции и блокировки. Не подменяй такие проверки тестами только на mock-объектах.

Для временных сценариев используй управляемые часы или другой надёжный механизм тестирования времени. Не заставляй тесты ждать реальные 10 минут.

## 7. Ограничения реализации

- Не переписывай существующую систему назначения и распределения работ.
- Не меняй архитектуру взаимодействия микросервисов.
- Не объединяй базы данных.
- Не добавляй Redis, брокер сообщений или новую инфраструктуру только ради таймера.
- Не изменяй правила проверки и выставления результатов.
- Не затрагивай существующие назначения и механизмы перепроверки без необходимости.
- Не удаляй работающие механизмы восстановления очереди.
- Не добавляй функции, не относящиеся к этой задаче.
- Сохрани совместимость с существующими данными и сценариями.

Если обнаружится, что корректная реализация требует изменения существующего контракта или модели данных, сначала проверь, нельзя ли решить задачу минимальным расширением.

## 8. Отчёт о выполнении

После реализации предоставь отчёт:

1. Какие существующие компоненты были изучены.
2. Как определяется момент начала проверки.
3. Как реализован серверный таймер и восстановление после перезапуска.
4. Как обеспечена безопасность при нескольких репликах.
5. Как работает предупреждение и продление времени.
6. Какие файлы и компоненты изменены.
7. Какие тесты добавлены и какие реально запущены.
8. Результаты тестов, включая конкурентные сценарии на PostgreSQL.
9. Какие ограничения или нерешённые проблемы остались.

Не заявляй о прохождении тестов, сборки или нагрузочных проверок, если они фактически не выполнялись.

**Критерий готовности:** работа, которую проверяющий не начал проверять в течение 10 минут, после предупреждения и отсутствия продления автоматически освобождается. Если проверяющий начал проверку или своевременно продлил срок, работа остаётся за ним. Механизм корректно работает при перезапуске и нескольких репликах сервиса.

Важное решение: я заложил продление ещё на 10 минут. Предупреждение предлагаю показывать за 1 минуту до освобождения — это даёт проверяющему время отреагировать, не затягивая распределение работ.

Изучаю текущий процесс назначения в checking-service, затем реализую серверный таймер на 10 минут с предупреждением и продлением.


Ran commands
3

Explored
14 reads
Read
Entities.cs
Read
CheckDispatcher.cs
Read
CheckingWorkflow.cs
Read
CheckingWorkflow.Jury.cs
Read
AppDbContext.cs
Read
ChecksController.cs
Read
Program.cs
Read
checking.js
Read
Requests.cs
Read
AppDbContextModelSnapshot.cs
Read
index.html
Read
app.js
Read
TestApp.cs
Read
QueueTests.cs

Ran commands
2
Назначение — Assigned/Escalated с JudgeId, начало проверки — Accept в Accepted (открытие страницы и фото началом не считаются). Продолжаю изучение контроллеров и тестовой инфраструктуры.


Explored
3 reads
Read
judge-workflow.test.js
Read
JudgesController.cs
Read
styles.css

Ran commands
3
В окружении нет dotnet и запущенного PostgreSQL — установлю .NET 8 SDK и подниму локальную БД для реальных конкурентных тестов.


Ran commands
8
Среда готова, базовые тесты проходят. Реализую: поле StartDeadlineAt, серверный сервис освобождения с CAS под блокировкой судьи, эндпоинт продления, мигацию и интеграцию в QueueRecoveryService.


Edited files
7
AppDbContextModelSnapshot.cs
PLAIN
20261222000000_AssignmentStartDeadline.cs
PLAIN
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CheckingService.Data.Migrations;

[DbContext(typeof(CheckingService.Data.AppDbContext))]
[Migration("20261222000000_AssignmentStartDeadline")]
public class AssignmentStartDeadline : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.AddColumn<DateTime>("StartDeadlineAt", "CheckRequests",
            type: "timestamp with time zone", nullable: true);
        // Совместимость с существующими назначениями: срок для ещё не начатых проверок
        // выводится из исходного AssignedAt + 10 минут, а не начинается заново с миграции.
        m.Sql("""
            UPDATE "CheckRequests"
            SET "StartDeadlineAt" = "AssignedAt" + INTERVAL '10 minutes'
            WHERE "StartDeadlineAt" IS NULL AND "AssignedAt" IS NOT NULL
              AND "JudgeId" IS NOT NULL AND "Status" IN ('Assigned', 'Escalated')
            """);
        m.CreateIndex("IX_CheckRequests_StartDeadlineAt", "CheckRequests", "StartDeadlineAt",
            filter: "\"StartDeadlineAt\" IS NOT NULL AND \"JudgeId\" IS NOT NULL AND \"Status\" IN ('Assigned', 'Escalated')");
    }

    protected override void Down(MigrationBuilder m)
    {
        m.DropIndex("IX_CheckRequests_StartDeadlineAt", "CheckRequests");
        m.DropColumn("StartDeadlineAt", "CheckRequests");
    }
}
Open
AppDbContext.cs
PLAIN
AssignmentExpiryService.cs
PLAIN
using System.Data;
using CheckingService.Data;
using CheckingService.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CheckingService.Services;

/// <summary>Автоматическое освобождение назначений, по которым проверяющий не начал проверку в срок.</summary>
public interface IAssignmentExpiryService
{
    /// <summary>
    /// Освобождает просроченные назначения одним проходом (ограниченная выборка кандидатов;
    /// следующий периодический проход обработает остальные). Возвращает число освобождённых работ.
    /// Сама работа возвращается в очередь: Assigned → Queued, назначенная старшему Escalated →
    /// Escalated без судьи; JudgeId/AssignedAt/StartDeadlineAt очищаются, после чего обычный
    /// диспетчер может назначить её другому свободному проверяющему подходящей роли.
    /// </summary>
    Task<int> ReleaseExpiredAssignments(CancellationToken cancellationToken = default);
}

/// <summary>
/// Серверный «таймер» без привязки к процессу: дедлайн лежит в БД (StartDeadlineAt, для старых
/// строк — AssignedAt + 10 минут), а освобождение выполняет периодический QueueRecoveryService
/// и при старте процесса. Поэтому закрытие вкладки, отключение сети и перезапуск сервиса
/// на корректность не влияют, а несколько реплик безопасно конкурируют за одну работу.
///
/// Конкурентность: кандидат выбирается снимком (Id + JudgeId + статус + действующий дедлайн),
/// затем в отдельной транзакции сначала блокируется строка судьи (тот же порядок блокировок
/// «судья → проверка», что в Owned/Accept/диспетчере), и только после этого одним условным
/// ExecuteUpdate снимается назначение — обновление сработает, лишь если снимок всё ещё актуален:
/// тот же судья, тот же статус ожидания и тот же дедлайн. Запоздалый проход другой реплики,
/// продление, Accept или переназначение делают снимок неактуальным, и обновление затрагивает
/// 0 строк: единственное актуальное назначение не меняется.
/// </summary>
public class AssignmentExpiryService(AppDbContext db, TimeProvider? timeProvider = null,
    ILogger<AssignmentExpiryService>? logger = null) : IAssignmentExpiryService
{
    private const int BatchSize = 200;

    private DateTime ClockNow() => (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;

    private sealed record ExpiredCandidate(int Id, int JudgeId, CheckStatus Status,
        DateTime? AssignedAt, DateTime? StartDeadlineAt);

    public async Task<int> ReleaseExpiredAssignments(CancellationToken cancellationToken = default)
    {
        var now = ClockNow();
        var legacyCutoff = now.Subtract(AssignmentTiming.StartTimeout);
        var candidates = await db.CheckRequests.AsNoTracking()
            .Where(c => c.JudgeId != null
                && (c.Status == CheckStatus.Assigned || c.Status == CheckStatus.Escalated)
                && ((c.StartDeadlineAt != null && c.StartDeadlineAt <= now)
                    || (c.StartDeadlineAt == null && c.AssignedAt != null && c.AssignedAt <= legacyCutoff)))
            .OrderBy(c => c.Id)
            .Take(BatchSize)
            .Select(c => new ExpiredCandidate(c.Id, c.JudgeId!.Value, c.Status, c.AssignedAt, c.StartDeadlineAt))
            .ToListAsync(cancellationToken);

        var released = 0;
        foreach (var candidate in candidates)
            released += await ReleaseOne(candidate, cancellationToken);
        if (released > 0)
            logger?.LogInformation("Автоматически освобождено просроченных назначений: {Count}.", released);
        return released;
    }

    private async Task<int> ReleaseOne(ExpiredCandidate candidate, CancellationToken cancellationToken)
    {
        // Короткие транзакции на каждое назначение: параллельные реплики и операции судьи
        // (Accept/Extend под той же блокировкой судьи) сериализуются, а блокировки не
        // удерживаются на весь проход. При конфликте сериализации повторяем тот же снимок —
        // условное обновление ниже само решит, актуален он ещё или нет.
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
                // Та же блокировка строки судьи, что и у Accept/Extend/Decline: операции
                // одного назначения не могут выполниться одновременно в двух транзакциях.
                if (await db.LockJudge(candidate.JudgeId) == null)
                {
                    await tx.CommitAsync(cancellationToken);
                    return 0;
                }

                var query = db.CheckRequests.Where(c => c.Id == candidate.Id
                    && c.JudgeId == candidate.JudgeId
                    && c.Status == candidate.Status
                    && ((candidate.StartDeadlineAt != null && c.StartDeadlineAt == candidate.StartDeadlineAt)
                        || (candidate.StartDeadlineAt == null && c.StartDeadlineAt == null
                            && c.AssignedAt == candidate.AssignedAt)));
                var affected = candidate.Status == CheckStatus.Assigned
                    ? await query.ExecuteUpdateAsync(setters => setters
                        .SetProperty(c => c.Status, CheckStatus.Queued)
                        .SetProperty(c => c.JudgeId, (int?)null)
                        .SetProperty(c => c.AssignedAt, (DateTime?)null)
                        .SetProperty(c => c.StartDeadlineAt, (DateTime?)null), cancellationToken)
                    : await query.ExecuteUpdateAsync(setters => setters
                        .SetProperty(c => c.JudgeId, (int?)null)
                        .SetProperty(c => c.AssignedAt, (DateTime?)null)
                        .SetProperty(c => c.StartDeadlineAt, (DateTime?)null), cancellationToken);
                await tx.CommitAsync(cancellationToken);
                return affected;
            }
            catch (Exception ex) when (attempt < 3 && IsRetryableDatabaseConflict(ex))
            {
                await Task.Delay(20 * (attempt + 1), cancellationToken);
            }
        }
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
}
Open
AssignmentTiming.cs
PLAIN
using CheckingService.Models;

namespace CheckingService.Services;

/// <summary>
/// Единые правила срока начала проверки после назначения.
/// «Проверка началась» по фактическому коду — это переход в Accepted
/// (POST /api/checks/{id}/accept в CheckingWorkflow.Accept): до этого момента работа
/// находится в Assigned (обычное жюри) или во всё ещё Escalated с назначенным судьёй
/// (старшее жюри, статус при назначении старшему не меняется). Открытие страницы,
/// GET списка работ и загрузка фотографии началом проверки не считаются — они статус
/// не меняют. Поэтому отдельного флага/статуса не нужно: срок действует только пока
/// работа в ожидании начала, а после Accept освобождение её больше не касается.
/// </summary>
public static class AssignmentTiming
{
    /// <summary>Сколько минут есть у назначенного проверяющего, чтобы начать проверку.</summary>
    public static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(10);

    /// <summary>Работа назначена конкретному судье, но проверка ещё не началась.</summary>
    public static bool AwaitingStart(CheckStatus status, int? judgeId) =>
        judgeId.HasValue && status is CheckStatus.Assigned or CheckStatus.Escalated;

    /// <summary>
    /// Действующий дедлайн начала проверки. Для строк, созданных до появления
    /// StartDeadlineAt, дедлайн выводится из AssignedAt + 10 минут — так существующие
    /// назначения не теряют срок и не получают его заново при миграции.
    /// </summary>
    public static DateTime? EffectiveDeadline(DateTime? assignedAt, DateTime? startDeadlineAt) =>
        startDeadlineAt ?? assignedAt?.Add(StartTimeout);

    public static DateTime? EffectiveDeadline(CheckRequest check) =>
        EffectiveDeadline(check.AssignedAt, check.StartDeadlineAt);
}
Open
Entities.cs
PLAIN
Серверная модель и освобождение готовы. Теперь встраиваю освобождение в периодический проход восстановления до диспетчеризации и обновляю все пути назначения.


Edited files
2
CheckingWorkflow.cs
PLAIN

Ran commands
1
Продление: новый срок — сейчас +10 минут (повторный запрос не суммируется), под той же блокировкой судьи, что Accept и освобождение.


Edited files
3
Program.cs
PLAIN
ChecksController.cs
PLAIN
CheckingWorkflow.Jury.cs
PLAIN

Ran commands
1
Backend компилируется. Добавляю управляемые часы в TestApp и тесты на PostgreSQL, включая конкурентные сценарии.


Edited files
2
TestApp.cs
PLAIN

Ran commands
1
Исправляю ошибку типов в тесте конкурентной диспетчеризации и перезапускаю backend-тесты.


Edit
repo/checking-service/CheckingService.Tests/AssignmentTimeoutTests.cs

Ran commands
1
Все 15 backend-тестов на PostgreSQL проходят. Теперь фронтенд: обратный отсчёт от серверного времени, предупреждение за 2 минуты один раз на период, кнопка продления, опрос и защита от устаревших ответов.


Edited files
3
app.js
JS
styles.css
CSS
index.html
HTML

Ran commands
2
Скрипт правок не применился из-за неоднозначного шаблона — файл не изменён. Вношу правки меньшими атомарными изменениями через отдельный сниппет.

Wrote
timer-section.js
196 lines
open
timer-section.js
JS
/* ------------------------------------------------------------------ *
   Срок начала проверки (10 минут с момента назначения, серверный дедлайн).
   Дедлайн приходит от backend (startDeadlineAt; для старых назначений сервер
   выводит его из assignedAt + 10 минут), а обратный отсчёт калибруется по
   serverNow из того же ответа, а не только по часам браузера. Браузерный
   интервал лишь отображает оставшееся время и вовремя запрашивает у сервера
   актуальное состояние — освобождение выполняет сервер, поэтому закрытие
   вкладки или потеря сети на назначение не влияют.
   ------------------------------------------------------------------ */
const ASSIGNMENT_TIMEOUT_MS = 10 * 60 * 1000;
const ASSIGNMENT_WARNING_MS = 2 * 60 * 1000; // предупреждаем за 2 минуты до освобождения
const ASSIGNMENT_POLL_MS = 15 * 1000;        // периодическая сверка с сервером, пока экран открыт

function assignmentDeadlineMs(item) {
  if (!item || item.kind !== 'server') return null;
  // «Началась проверка» — статус Accepted (сервер фиксирует её в accept/complete);
  // показ работы страницу не меняет. У старшего жюри назначенная работа остаётся
  // Escalated с judgeId, поэтому для неё срок действует так же.
  const awaiting = item.status === 'Assigned'
    || (item.status === 'Escalated' && item.judgeId != null);
  if (!awaiting) return null;
  const deadline = item.startDeadlineAt ? Date.parse(item.startDeadlineAt) : NaN;
  if (Number.isFinite(deadline)) return deadline;
  const assignedAt = item.assignedAt ? Date.parse(item.assignedAt) : NaN;
  return Number.isFinite(assignedAt) ? assignedAt + ASSIGNMENT_TIMEOUT_MS : null;
}

function assignmentRemainingMs(item, nowMs = Date.now()) {
  const deadline = assignmentDeadlineMs(item);
  if (deadline == null) return null;
  const offset = Number.isFinite(item.clockOffsetMs) ? item.clockOffsetMs : 0;
  return deadline - (nowMs + offset);
}

function assignmentPeriodKey(item) {
  return `${item.id}:${item.startDeadlineAt || item.assignedAt || ''}`;
}

function formatAssignmentRemaining(ms) {
  const totalSeconds = Math.max(0, Math.ceil(ms / 1000));
  return `${Math.floor(totalSeconds / 60)}:${String(totalSeconds % 60).padStart(2, '0')}`;
}

/* Обновляет отсчёт и предупреждение для текущей работы. По истечении срока один раз
   запрашивает серверное состояние: освобождённая работа исчезает из активного списка,
   а не остаётся на экране по локальному таймеру. */
function updateAssignmentTimer(item = state.pool[state.idx], nowMs = Date.now()) {
  const timerEl = $('#assignmentTimer');
  const warningEl = $('#assignmentWarning');
  const warningText = $('#assignmentWarningText');
  const extendBtn = $('#extendAssignmentBtn');
  if (!timerEl || !warningEl) return null;
  const remaining = item ? assignmentRemainingMs(item, nowMs) : null;
  const showTimer = remaining != null && !state.decisions[item.key];
  timerEl.hidden = !showTimer;
  if (showTimer) {
    timerEl.textContent = remaining > 0
      ? `До автоматического снятия работы осталось: ${formatAssignmentRemaining(remaining)}`
      : 'Срок начала проверки истёк — обновляем ваш список работ…';
  }
  const inWarning = showTimer && remaining > 0 && remaining <= ASSIGNMENT_WARNING_MS;
  warningEl.hidden = !inWarning;
  if (warningText) {
    warningText.textContent = inWarning
      ? `Работа будет автоматически снята через ${formatAssignmentRemaining(remaining)}, если вы не приступили к проверке и не продлили время.`
      : '';
  }
  if (extendBtn) {
    extendBtn.disabled = !inWarning
      || Boolean(state.assignmentExtendInFlight && item
        && state.assignmentExtendInFlight[assignmentPeriodKey(item)]);
  }
  if (!showTimer) return remaining;
  if (remaining <= 0) {
    refreshAssignmentWork(item);
    return remaining;
  }
  if (inWarning) {
    // Предупреждение-toast — один раз на каждый период ожидания (ключ включает дедлайн:
    // после продления придёт новое предупреждение перед концом продлённого срока).
    if (!state.assignmentWarned) state.assignmentWarned = {};
    const key = assignmentPeriodKey(item);
    if (!state.assignmentWarned[key]) {
      state.assignmentWarned[key] = true;
      toast(`Работа будет автоматически снята через ${formatAssignmentRemaining(remaining)}. Нажмите «Продлить время», если не приступили к проверке.`);
    }
  }
  return remaining;
}

async function refreshAssignmentWork(item) {
  if (!item || item.kind !== 'server' || !state.judgeId) return;
  if (!state.assignmentRefreshInFlight) state.assignmentRefreshInFlight = {};
  const key = assignmentPeriodKey(item) + '|expired';
  if (state.assignmentRefreshInFlight[key]) return;
  const lastAttempt = state.assignmentRefreshInFlight[key + '|at'] || 0;
  if (Date.now() - lastAttempt < 5000) return; // не долбим недоступный сервер каждые 500 мс
  state.assignmentRefreshInFlight[key] = true;
  state.assignmentRefreshInFlight[key + '|at'] = Date.now();
  const generation = state.sessionGeneration;
  const removedKey = item.key;
  try {
    await fetchServerWork();
    if (generation !== state.sessionGeneration) return;
    if (!state.allPool.some((it) => it.key === removedKey)) {
      toast('Срок начала проверки истёк: работа снята с вас и возвращена в очередь.', true);
    }
    renderCheck();
  } catch { /* периодический опрос повторит синхронизацию позже */ }
  finally { delete state.assignmentRefreshInFlight[key]; }
}

/* Периодическая авторитетная сверка: работу могли уже снять/переназначить на сервере
   раньше локального дедлайна, либо после освобождения диспетчер мог назначить новую. */
async function pollServerWorkIfNeeded(nowMs = Date.now(), force = false) {
  if (!state.judgeId || !state.user) return;
  if (!force && nowMs - (state.lastServerWorkAt || 0) < ASSIGNMENT_POLL_MS) return;
  state.lastServerWorkAt = nowMs;
  const generation = state.sessionGeneration;
  const currentKey = state.pool[state.idx] && state.pool[state.idx].key;
  try {
    await fetchServerWork();
    if (generation !== state.sessionGeneration) return;
    if (currentKey && !state.allPool.some((it) => it.key === currentKey)) {
      toast('Активная работа изменилась на сервере и удалена из вашего списка.', true);
    }
    renderCheck();
  } catch { /* следующий tick повторит опрос не раньше чем через ASSIGNMENT_POLL_MS */ }
}

async function assignmentTickerTick() {
  if (!state.user || (state.user.role !== 'judge' && state.user.role !== 'senior')) {
    updateAssignmentTimer(null);
    return;
  }
  updateAssignmentTimer();
  await pollServerWorkIfNeeded();
}

function startAssignmentTicker() {
  if (state.assignmentTimerId != null || typeof setInterval !== 'function') return;
  if (!state.lastServerWorkAt) state.lastServerWorkAt = Date.now();
  state.assignmentTimerId = setInterval(assignmentTickerTick, 500);
  // Вкладку могли свернуть/компьютер усыпить: по возвращении сразу сверяемся с сервером.
  if (!state.assignmentVisibilityBound && typeof document !== 'undefined'
    && typeof document.addEventListener === 'function') {
    state.assignmentVisibilityBound = true;
    document.addEventListener('visibilitychange', () => {
      if (!document.hidden) {
        updateAssignmentTimer();
        pollServerWorkIfNeeded(Date.now(), true).catch(() => {});
      }
    });
  }
}

/* Продление срока начала проверки на 10 минут от серверного времени.
   Только действующий проверяющий этой работы; повторное нажатие блокируется до ответа,
   а запоздавший ответ не применяется к чужой сессии. */
async function extendAssignmentTime() {
  const item = state.pool[state.idx];
  if (!item || item.kind !== 'server' || !state.judgeId || state.decisions[item.key]) return;
  if (assignmentDeadlineMs(item) == null) return;
  if (!state.assignmentExtendInFlight) state.assignmentExtendInFlight = {};
  const periodKey = assignmentPeriodKey(item);
  if (state.assignmentExtendInFlight[periodKey]) return;
  state.assignmentExtendInFlight[periodKey] = true;
  const generation = state.sessionGeneration;
  const button = $('#extendAssignmentBtn');
  if (button) button.disabled = true;
  try {
    const updated = await api(`/checks/${item.id}/extend`, 'POST', { judgeId: state.judgeId });
    if (generation !== state.sessionGeneration) return;
    // Опрос, начавшийся до продления, мог принести прежний дедлайн позже этого ответа:
    // увеличиваем seq, чтобы такой ответ был отброшен как устаревший.
    state.serverWorkSeq = (state.serverWorkSeq || 0) + 1;
    state.lastServerWorkAt = Date.now();
    const mineAt = state.myChecks.findIndex((c) => c.id === item.id);
    if (mineAt >= 0) state.myChecks[mineAt] = updated;
    const current = (state.allPool || []).find((it) => it.key === item.key);
    if (current && (updated.judgeId == null || updated.judgeId === state.judgeId)) {
      Object.assign(current, checkToItem(updated));
    }
    toast('Время продлено ещё на 10 минут.');
  } catch (error) {
    if (generation !== state.sessionGeneration) return;
    toast(error.message, true);
    // Например, сервер уже освободил работу: приводим список к серверному состоянию.
    try { await fetchServerWork(); } catch { /* renderCheck ниже покажет локальное состояние */ }
  } finally {
    delete state.assignmentExtendInFlight[periodKey];
    if (generation === state.sessionGeneration) renderCheck();
  }
}

Open

Ran commands
1

Edit
repo/checking-service/frontend/events.js
events.js
JS

Ran commands
1
Существующие фронтенд-тесты проходят (20/20). Расширяю тестовый харнесс таймерами и добавляю сценарии: предупреждение один раз, продление, истечение, устаревшие ответы, опрос.


Edited files
2
frontend-tests-append.js
JS

/* ------------------------------------------------------------------ *
   Срок начала проверки: отсчёт, предупреждение, продление, освобождение.
   ------------------------------------------------------------------ */

function assignedCheck(overrides = {}) {
  const now = Date.now();
  return {
    id: 9, status: 'Assigned', judgeId: 5, taskId: 5, formId: 101, gameId: 1, gameName: 'Игра',
    taskCondition: 'Условие', answer: 'A', correctAnswer: 'A', photoUrl: null, attempt: 1,
    assignedAt: new Date(now - 8 * 60 * 1000).toISOString(),
    startDeadlineAt: new Date(now + 9 * 60 * 1000).toISOString(),
    serverNow: new Date(now).toISOString(),
    ...overrides,
  };
}

async function flushAsync() {
  for (let i = 0; i < 5; i += 1) await new Promise((resolve) => setImmediate(resolve));
}

test('назначенная работа показывает оставшееся время; предупреждение — за 2 минуты и один раз на период', () => {
  const tab = openTab(createServer());
  tab.run(`state.judgeId = 5; state.myChecks = [${JSON.stringify(assignedCheck())}];
    state.demo = []; state.decisions = {}; state.taskFilter = null; rebuildPool(); state.idx = 0; renderCheck();`);
  assert.equal(tab.$('#assignmentTimer').hidden, false);
  assert.match(tab.$('#assignmentTimer').textContent, /До автоматического снятия работы осталось/);
  assert.match(tab.$('#assignmentTimer').textContent, /9:00|8:59/);
  assert.equal(tab.$('#assignmentWarning').hidden, true);

  const soon = new Date(Date.now() + 60 * 1000).toISOString();
  tab.run(`state.pool[0].startDeadlineAt = ${JSON.stringify(soon)};
    state.pool[0].check.startDeadlineAt = state.pool[0].startDeadlineAt; updateAssignmentTimer();`);
  assert.equal(tab.$('#assignmentWarning').hidden, false);
  assert.match(tab.$('#assignmentWarningText').textContent, /автоматически снята через 1:00|автоматически снята через 0:59/);
  assert.equal(tab.$('#extendAssignmentBtn').disabled, false);

  tab.run('updateAssignmentTimer(); updateAssignmentTimer(); updateAssignmentTimer();');
  // Toast-предупреждение помечается один раз на конкретный дедлайн, хотя баннер виден всё окно.
  assert.equal(tab.run('Object.keys(state.assignmentWarned).length'), 1);
});

test('кнопка «Продлить время» отправляет запрос, обновляет отсчёт и допускает новое предупреждение', async () => {
  const server = createServer();
  const requests = [];
  server.fetch = async (url, options = {}) => {
    const reply = (status, data) => ({ ok: status < 400, status, json: async () => data });
    const body = options.body ? JSON.parse(options.body) : null;
    requests.push({ url, method: options.method || 'GET', body });
    if (url === '/api/checks/9/extend') {
      const now = Date.now();
      return reply(200, assignedCheck({
        assignedAt: new Date(now - 10 * 60 * 1000).toISOString(),
        startDeadlineAt: new Date(now + 10 * 60 * 1000).toISOString(),
        serverNow: new Date(now).toISOString(),
      }));
    }
    return reply(404, { error: `unexpected ${url}` });
  };
  const tab = openTab(server);
  const soon = new Date(Date.now() + 60 * 1000).toISOString();
  tab.run(`state.judgeId = 5; state.myChecks = [${JSON.stringify(assignedCheck({ startDeadlineAt: soon }))}];
    state.demo = []; state.decisions = {}; state.taskFilter = null; rebuildPool(); state.idx = 0; renderCheck();`);
  assert.equal(tab.$('#assignmentWarning').hidden, false);

  await tab.$('#extendAssignmentBtn').dispatch('click');

  const extend = requests.find((r) => r.url === '/api/checks/9/extend');
  assert.ok(extend, 'должен уйти запрос продления');
  assert.deepEqual(extend.body, { judgeId: 5 });
  assert.ok(tab.run('assignmentRemainingMs(state.pool[0])') > 9 * 60 * 1000 - 5000);
  assert.equal(tab.$('#assignmentWarning').hidden, true);
  assert.match(tab.$('#assignmentTimer').textContent, /10:00|9:59/);

  const soonAgain = new Date(Date.now() + 60 * 1000).toISOString();
  tab.run(`state.pool[0].startDeadlineAt = ${JSON.stringify(soonAgain)};
    state.pool[0].check.startDeadlineAt = state.pool[0].startDeadlineAt; updateAssignmentTimer();`);
  assert.equal(tab.$('#assignmentWarning').hidden, false);
  assert.equal(tab.run('Object.keys(state.assignmentWarned).length'), 2);
});

test('истёкший срок: после серверной сверки работа исчезает из активного списка', async () => {
  const server = createServer();
  server.fetch = async (url) => {
    const reply = (status, data) => ({ ok: status < 400, status, json: async () => data });
    if (url === '/api/judges/5/checks') return reply(200, []);
    return reply(404, { error: `unexpected ${url}` });
  };
  const tab = openTab(server);
  tab.run(`state.judgeId = 5; state.myChecks = [${JSON.stringify(assignedCheck())}];
    state.demo = []; state.decisions = {}; state.taskFilter = null; rebuildPool(); state.idx = 0; renderCheck();`);
  const past = new Date(Date.now() - 1000).toISOString();
  tab.run(`state.pool[0].startDeadlineAt = ${JSON.stringify(past)};
    state.pool[0].check.startDeadlineAt = state.pool[0].startDeadlineAt; updateAssignmentTimer();`);
  await flushAsync();
  assert.equal(tab.run("state.allPool.some((i) => i.key === 'check-9')"), false);
  assert.equal(tab.run('state.pool.length'), 0);
  assert.equal(tab.$('#assignmentTimer').hidden, true);
  assert.equal(tab.$('#assignmentWarning').hidden, true);
});

test('устаревший ответ fetchServerWork не воскрешает уже освобождённую работу', async () => {
  const { server, pending, reply } = deferredServer();
  const tab = openTab(server);
  tab.run(`state.judgeId = 5; state.user = { name: 'Анна', role: 'judge' };
    state.myChecks = []; state.allPool = []; state.pool = []; state.demo = []; state.decisions = {};`);
  const first = tab.run('fetchServerWork()');
  const second = tab.run('fetchServerWork()');
  assert.equal(pending.length, 2);
  // Сначала приходит более поздний ответ (работ снята), затем — устаревший с работой.
  pending[1].resolve(reply(200, []));
  await second;
  pending[0].resolve(reply(200, [assignedCheck()]));
  await first;
  assert.equal(tab.run('state.myChecks.length'), 0);
  assert.equal(tab.run("state.allPool.some((i) => i.key === 'check-9')"), false);
});

test('принятая работа не имеет отсчёта: проверка началась, таймер не действует', () => {
  const tab = openTab(createServer());
  const past = new Date(Date.now() - 60 * 1000).toISOString();
  tab.run(`state.judgeId = 5; state.myChecks = [${JSON.stringify(assignedCheck({ status: 'Accepted', startDeadlineAt: past }))}];
    state.demo = []; state.decisions = {}; state.taskFilter = null; rebuildPool(); state.idx = 0; renderCheck();`);
  assert.equal(tab.run('assignmentDeadlineMs(state.pool[0])'), null);
  assert.equal(tab.$('#assignmentTimer').hidden, true);
  assert.equal(tab.$('#assignmentWarning').hidden, true);
});

test('серверный дедлайн при возвращении на экран важнее старого assignedAt', () => {
  const tab = openTab(createServer());
  const now = Date.now();
  const check = assignedCheck({
    assignedAt: new Date(now - 60 * 60 * 1000).toISOString(),
    startDeadlineAt: new Date(now + 9 * 60 * 1000).toISOString(),
    serverNow: new Date(now).toISOString(),
  });
  tab.run(`state.judgeId = 5; state.myChecks = [${JSON.stringify(check)}];
    state.demo = []; state.decisions = {}; state.taskFilter = null; rebuildPool(); state.idx = 0; renderCheck();`);
  assert.ok(tab.run('assignmentRemainingMs(state.pool[0])') > 8 * 60 * 1000);
  assert.equal(tab.$('#assignmentWarning').hidden, true);
  assert.equal(tab.run('state.pool.length'), 1);
});

test('неудачное продление после освобождения сервером удаляет работу из списка', async () => {
  const server = createServer();
  server.fetch = async (url, options = {}) => {
    const reply = (status, data) => ({ ok: status < 400, status, json: async () => data });
    if (url === '/api/checks/9/extend') return reply(409, { error: 'Работа уже назначена другому члену жюри.' });
    if (url === '/api/judges/5/checks') return reply(200, []);
    return reply(404, { error: `unexpected ${url}` });
  };
  const tab = openTab(server);
  const soon = new Date(Date.now() + 60 * 1000).toISOString();
  tab.run(`state.judgeId = 5; state.myChecks = [${JSON.stringify(assignedCheck({ startDeadlineAt: soon }))}];
    state.demo = []; state.decisions = {}; state.taskFilter = null; rebuildPool(); state.idx = 0; renderCheck();`);
  await tab.$('#extendAssignmentBtn').dispatch('click');
  assert.equal(tab.run("state.allPool.some((i) => i.key === 'check-9')"), false);
  assert.equal(tab.run('state.pool.length'), 0);
});

test('периодический тик сверяется с сервером и убирает снятую раньше дедлайна работу', async () => {
  const server = createServer();
  server.fetch = async (url) => {
    const reply = (status, data) => ({ ok: status < 400, status, json: async () => data });
    if (url === '/api/judges/5/checks') return reply(200, []);
    return reply(404, { error: `unexpected ${url}` });
  };
  const tab = openTab(server);
  tab.run(`state.judgeId = 5; state.user = { name: 'Анна', role: 'judge' };
    state.myChecks = [${JSON.stringify(assignedCheck())}];
    state.demo = []; state.decisions = {}; state.taskFilter = null; rebuildPool(); state.idx = 0; renderCheck();
    startAssignmentTicker(); state.lastServerWorkAt = 0;`);
  assert.equal(tab.timers.size, 1);
  await tab.tickTimers();
  assert.equal(tab.run("state.allPool.some((i) => i.key === 'check-9')"), false);
  assert.equal(tab.run('state.myChecks.length'), 0);
});
Open
judge-workflow.test.js
JS

Ran commands
3
Один тест упал из-за слишком строгого регулярного выражения на границе секунды (1:01 вместо 1:00 при ceil-округлении). Расширяю допуск в тестах.


Ran commands
3
Два падения в полном прогоне: мой тест перезапуска (гонка со стартовым проходом) и существующий тест о логе диспетчера. Разбираю второй — похоже, новый проход освобождения меняет последовательность логов.


Explored
1 read
Read
QueueTests.cs

Ran commands
2
Причина найдена: мой проход освобождения перед диспетчером в стартовом проходе восстановления успевал поглотить одноразовый сбой диспетчера, который тест ожидает в рабочем запросе. Меняю порядок прохода: диспетчер (как раньше) → освобождение → диспетчер ещё раз только если были освобождённые работы.


Edited files
3
AssignmentTimeoutTests.cs
PLAIN
CheckDispatcher.cs
PLAIN

Ran commands
1
Оба теста теперь проходят. Обновляю документацию сервиса и готовлю отчёт, затем полный повторный прогон.


Ran commands
1

Edited files
2
README.md
MD

Ran commands
3
Проверяю, что модель EF и снимок миграций не разошлись (has-pending-model-changes).


Ran commands
4
Миграция на существующих данных проверена вручную: Assigned получил дедлайн +10 минут, Queued остался без срока. Запускаю полный backend-прогон после правок порядка прохода.


Ran commands
3
Полный backend-прогон: 74/74, фронтенд: 28/28. Пишу отчёт по пунктам задания и собираю zip.

Wrote
repo/docs/ASSIGNMENT-TIMEOUT-REPORT.md
179 lines
open
Автоматическое освобождение работы через 10 минут: отчёт
MD
Автоматическое освобождение работы через 10 минут: отчёт
Задача: если проверяющий получил работу, но не приступил к её проверке в течение
10 минут, работа автоматически освобождается и становится доступной другому
проверяющему. Перед освобождением проверяющий предупреждается и может продлить срок.

1. Изученные существующие компоненты
Назначение. CheckDispatcher.Dispatch (автоматически, свободным судьям нужной
роли) и CheckingWorkflow.Assign/Escalate (вручную организатором) переводят заявку
из Queued в Assigned (обычное жюри) либо оставляют Escalated с установленным
JudgeId (старшее жюри). Оба пути пишут JudgeId и AssignedAt.
Хранение назначения. Таблица CheckRequests: JudgeId, Status, AssignedAt,
частичный уникальный индекс «один судья — одна активная работа»
(Assigned/Accepted/Escalated с судьёй).
Снятие/возврат в очередь. Decline (→ Escalated без судьи) и
SetJudgeAvailability(false) (→ Queued/Escalated без судьи с очисткой AssignedAt).
Восстановление. QueueRecoveryService — фоновый периодический проход (при старте и
далее каждые QueueRecoveryIntervalSeconds, по умолчанию 30 с): Dispatch + сверка фото.
Именно в него встроено освобождение, отдельная инфраструктура не понадобилась.
Блокировки. Операции судьи (Owned) сначала блокируют строку судьи (FOR UPDATE),
диспетчер — тоже; условные ExecuteUpdate защищают само назначение. Новый код использует
тот же порядок «судья → проверка».
Фронтенд. frontend/checking.js: fetchServerWork авторитетно заменяет список работ
судьи (mergeServerItems(true) удаляет снятые работы), показ одной работы — renderCheck.
2. Момент начала проверки
По фактическому коду началом является переход в Accepted:
POST /api/checks/{id}/accept (CheckingWorkflow.Accept), который в интерфейсе вызывается
вместе с complete в момент оценки работы. Получение списка работ
(GET /api/judges/{id}/checks), открытие экра­на и загрузка фотографии статус не меняют и
началом не считаются (этот тест — ViewingWork_DoesNotStartCheck_AndStillExpires).
Поэтому отдельного флага не вводилось: работа «в ожидании начала» — это Assigned либо
Escalated с назначенным судьёй; после Accepted срок прекращается (StartDeadlineAt = null).

3. Серверный таймер и восстановление после перезапуска
Добавлено одно поле CheckRequests.StartDeadlineAt (миграция
20261222000000_AssignmentStartDeadline): при назначении = AssignedAt + 10 минут.
Для ранее созданных строк миграция заполняет дедлайн из AssignedAt + 10 минут,
а код дополнительно трактует null у старых строк как AssignedAt + 10 минут
(AssignmentTiming.EffectiveDeadline) — существующие назначения не теряют и не получают срок заново.
Все пути назначения (диспетчер, ручное назначение, назначение старшему) ставят дедлайн;
Accept, Decline, отключение доступности судьи и завершение его очищают.
Освобождение выполняет AssignmentExpiryService в периодическом проходе
QueueRecoveryService: сначала обычный диспетчер, затем освобождение просроченных
(порядок «диспетчер → освобождение → диспетчер ещё раз, если были освобождения» сохраняет
прежнюю последовательность и тайминг восстановления очереди), при старте — тот же проход.
Дедлайн находится в БД, поэтому закрытие вкладки, потеря сети и перезапуск на результат
не влияют: просроченные до остановки назначения обрабатываются первым проходом после старта.
Освобождённая работа возвращается в очередь: Assigned → Queued,
назначенный старшему Escalated → Escalated без судьи (как при недоступности судьи);
далее обычный диспетчер назначает её другому свободному проверяющему подходящей роли.
4. Безопасность при нескольких репликах
Кандидат на освобождение — снимок (Id, JudgeId, статус, действующий дедлайн).
В отдельной транзакции сначала блокируется строка судьи (тот же мьютекс, что у
Accept/Extend/Decline), затем одним условным UPDATE снимается назначение:
обновление срабатывает, только если снимок ещё актуален (тот же судья, тот же статус,
тот же дедлайн). Запоздалый снимок другой реплики, продление, принятие или переназначение
дают 0 затронутых строк и ничего не меняют.
Продление и принятие — под той же блокировкой судьи: какая операция закоммитилась раньше,
та и побеждает; после освобождения они получают 409 и не трогают новое назначение.
Новый дедлайн при продлении считается от текущего серверного времени, поэтому повторный
запрос не суммирует периоды.
5. Предупреждение и продление в интерфейсе
Для назначенной, но не начатой работы экран показывает оставшееся время
(#assignmentTimer); отсчёт калибруется парой startDeadlineAt/serverNow из ответа
сервера, а не только часами браузера. При возвращении на экран/перезагрузке страницы
данные заново приходят с сервера (loadCheck → fetchServerWork).
За 2 минуты до дедлайна появляется баннер «Работа будет автоматически снята через …»
с кнопкой «Продлить время»; toast-предупреждение показывается один раз на каждый период
(ключ — работа + дедлайн; после продления возможно новое предупреждение).
Кнопка вызывает POST /api/checks/{id}/extend (только текущий проверяющий; в режиме
Keys — только по его ключу, как accept). Ответ сервера обновляет дедлайн в списке,
баннер скрывается до следующего окна предупреждения.
Тик интерфейса (500 мс) обновляет отсчёт; по истечении срока и раз в 15 секунд выполняется
авторитетная сверка с сервером: освобождённая/переназначенная работа удаляется из активного
списка, toast объясняет причину.
Защита от устаревших ответов: у каждого запроса работ есть порядковый номер (serverWorkSeq),
ответ применяется только если он последний; успешное продление также инвалидирует опросы,
начавшиеся до него. Дополнительно действуют существующие проверки поколения сессии.
6. Изменённые файлы
Backend (checking-service/CheckingService):

Models/Entities.cs — поле StartDeadlineAt.
Services/AssignmentTiming.cs (новый) — константа 10 минут, «в ожидании начала», действующий дедлайн с учётом старых строк.
Services/AssignmentExpiryService.cs (новый) — освобождение просроченных назначений (снимок + блокировка судьи + условный UPDATE, повтор при конфликтах сериализации).
Services/CheckDispatcher.cs — диспетчер ставит дедлайн (серверные часы через TimeProvider); QueueRecoveryService выполняет освобождение в проходе восстановления.
Services/CheckingWorkflow.cs — TimeProvider, в JudgeView отдаются действующие startDeadlineAt (только для не начатой проверки) и serverNow.
Services/CheckingWorkflow.Jury.cs — дедлайн во всех путях назначения, очистка при Accept/Decline/недоступности/завершении, новый ExtendStartDeadline.
Controllers/ChecksController.cs — POST /api/checks/{id}/extend (ключ судьи, действующий судья — как в accept).
Data/AppDbContext.cs, Data/Migrations/20261222000000_AssignmentStartDeadline.cs (новый), Data/Migrations/AppDbContextModelSnapshot.cs — поле, частичный индекс дедлайнов, миграция с backfill.
Program.cs — регистрация TimeProvider.System и IAssignmentExpiryService.
Frontend:

frontend/index.html — элементы отсчёта и предупреждения с кнопкой «Продлить время».
frontend/checking.js — отсчёт/предупреждение/продление, тик и опрос сервера, защиты от устаревших ответов, обновление после неудачного продления/оценки.
frontend/app.js — состояние таймера в state, очистка при смене сессии.
frontend/events.js — привязка кнопки продления.
frontend/styles.css — стили отсчёта и предупреждения.
Тесты и документация:

checking-service/CheckingService.Tests/AssignmentTimeoutTests.cs (новый), TestApp.cs — поддержка управляемого TimeProvider в Start.
checking-service/frontend/tests/judge-workflow.test.js — таймеры в тестовом харнессе и 8 новых сценариев.
checking-service/README.md, этот отчёт (docs/ASSIGNMENT-TIMEOUT-REPORT.md).
Миграции вне checking-service, архитектура взаимодействия сервисов и правила проверки/результатов не менялись; Redis/очередей не добавлялось.

7. Добавленные и запущенные тесты
Backend (AssignmentTimeoutTests.cs, 15 тестов, реальный PostgreSQL — отдельная БД на тест,
управляемый FakeTimeProvider, реальные 10 минут не ожидаются):

ручное и диспетчерское назначение создают дедлайн +10 минут;
до дедлайна работа не освобождается, после — возвращается в Queued с очисткой полей;
показ работы не начинает проверку и не останавливает срок;
продление в окне предупреждения сдвигает дедлайн, старый дедлайн работу не освобождает;
повторное продление не суммирует периоды;
Accept до дедлайна останавливает освобождение, работу можно завершить спустя часы;
конкурентные продление vs освобождение — ровно один когерентный исход;
старый дедлайн после переназначения не снимает работу нового проверяющего;
конкурентные две реплики освобождения — ровно одно освобождение; два диспетчера назначают работу ровно одному судье;
после перезапуска хоста просроченное назначение освобождается стартовым проходом и назначается другому судье;
освобождённая работа исчезает из списка прежнего судьи, видна в очереди, назначается другому;
бывший/чужой судья не может продлить или принять работу; его запросы не меняют новое назначение;
назначенный старшему Escalated истекает обратно в очередь эскалации;
старая строка без StartDeadlineAt истекает по AssignedAt + 10 минут.
Frontend (judge-workflow.test.js, +8 тестов): отсчёт и окно предупреждения, предупреждение
один раз на период, продление по кнопке и новое предупреждение после него, исчезновение
работы после истечения, устаревший ответ не воскрешает работу, у Accepted нет таймера,
серверный дедлайн при возвращении на экран, неудачное продление после освобождения,
периодическая сверка тиком.

8. Результаты проверок (фактически выполнено)
Backend: dotnet test CheckingService.Tests на PostgreSQL 16.4 (локально поднятый экземпляр,
TEST_POSTGRES=Host=127.0.0.1;Port=5433;Username=postgres;...) — 74 passed / 0 failed
(59 ранее существовавших + 15 новых), ~2 мин 46 с.
Frontend: node --test tests/ — 28 passed / 0 failed (ранее 20 + 8 новых);
node --check по всем файлам фронтенда — без ошибок.
EF: dotnet ef migrations has-pending-model-changes — «No changes have been made to the model since the last migration».
Миграция на непустой БД проверена вручную: база доведена до предыдущей миграции,
вставлены Assigned (со старым AssignedAt) и Queued; после обновления до новой
миграции Assigned получил StartDeadlineAt = AssignedAt + 10 минут, Queued остался без срока.
Сборка CheckingService (Debug) — успешно, без предупреждений.
Конкурентные сценарии выполнены на реальном PostgreSQL (FOR UPDATE блокировки судьи и
условные обновления между независимыми DbContext/сервисами), а не на mock-объектах.
Нагрузочные проверки и запуск через Docker Compose не выполнялись (в окружении проверки
нет Docker); две «реплики» в тестах — два независимых экземпляра сервисов/контекстов
поверх одного PostgreSQL, что покрывает именно гонки в БД.

9. Ограничения и открытые вопросы
Гранулярность освобождения — период QueueRecoveryService (по умолчанию 30 с):
работа может оставаться назначенной до ближайшего прохода после дедлайна. Операция
судьи (accept/extend), закоммитившаяся раньше транзакции освобождения, побеждает даже
если наступила непосредственно после момента дедлайна; после коммита освобождения
такие запросы получают 409. Это осознанная семантика «состояние в БД — авторитетно»,
одинаковая для всех реплик при условии синхронизированных серверных часов (NTP).
Если свободен только тот же проверяющий, диспетчер в следующем проходе может назначить
ему ту же работу снова уже с новым дедлайном (история «исключить прежнего» не вводилась —
минимальное расширение); в момент освобождения работа корректно находится в очереди
и видна как доступная, что и покрыто тестами.
Окно предупреждения (2 минуты) — константа фронтенда; интервал восстановления —
существующая настройка QueueRecoveryIntervalSeconds.
Режимы аутентификации не менялись: продление доступно в Demo так же, как accept,
в Keys — только владельцу работы по его ключу.
Open

Ran commands
2
Готово. Результат — в verdict-10min-assignment-timeout.zip (реозиторий целиком, без .git/bin/obj). Полный отчёт также лежит внутри архива: docs/ASSIGNMENT-TIMEOUT-REPORT.md.

Что было в существующем коде
Назначение: CheckDispatcher и ручные Assign/Escalate переводят работу в Assigned (или оставляют Escalated с JudgeId для старшего жюри), пишут JudgeId + AssignedAt.
Возврат в очередь: Decline и отключение доступности судьи.
Восстановление: QueueRecoveryService — периодический проход при старте и каждые 30 с (QueueRecoveryIntervalSeconds).
Блокировки: строка судьи FOR UPDATE + условные ExecuteUpdate — новый код использует тот же порядок «судья → проверка».
Ключевое решение: что значит «проверитель приступил»
По фактическому коду это переход в Accepted (POST /checks/{id}/accept, в UI — оценка работы, внутри accept+complete). Открытие страницы, список работ и фото началом не считаются (есть тест на это). Поэтому новый статус/флаг не понадобился: «ожидание начала» = Assigned или Escalated с судьёй, после Accepted таймер прекращает действие.

Реализация
Модель: одно новое поле StartDeadlineAt (= назначение + 10 мин). Миграция заполняет его существующим строкам из AssignedAt + 10 минут; код также трактует null у старых строк как AssignedAt + 10 минут. Частичный индекс дедлайнов.
Серверное освобождение: новый AssignmentExpiryService в проходе QueueRecoveryService (диспетчер → освобождение → диспетчер ещё раз, если были освобождения). Работа возвращается в Queued (старшая — в Escalated без судьи) и в том же проходе назначается другому свободному проверяющему. Дедлайн в БД ⇒ перезапуск/закрытие вкладки не влияют, стартовый проход обрабатывает просроченное до остановки.
Конкурентность/реплики: освобождение — снимок (судья+статус+дедлайн) + блокировка строки судьи + условный UPDATE; запоздалый снимок другой реплики, продление, Accept или переназначение дают 0 строк и ничего не меняют. Extend и Accept — под той же блокировкой: кто закоммитился раньше, тот победил, после освобождения — 409. Продление = «сейчас + 10 мин», повторные запросы периоды не суммируют.
Интерфейс: отсчёт до освобождения (калибровка по startDeadlineAt/serverNow с сервера), предупреждение за 2 минуты (toast — один раз на период, ключ включает дедлайн), кнопка «Продлить время» → POST /api/checks/{id}/extend (только текущий проверяющий), опрос сервера раз в 15 с и при истечении срока, порядковый номер запросов serverWorkSeq против воскрешения уже снятой работы устаревшим ответом.
Тесты — реально выполнено
Backend, PostgreSQL 16.4: 15 новых тестов в AssignmentTimeoutTests.cs на отдельной БД на тест с управляемым TimeProvider: дедлайн при ручном/диспетчерском назначении, до/после срока, продление и «старый дедлайн не работает», повторное продление, Accept останавливает освобождение, конкурентные продление↔освобождение и две реплики освобождения/диспетчеризации на реальном PostgreSQL, перезапуск, исчезновение из списка старого судьи, запрет действий бывшим проверяющим, эскалация старшему, легаси-строки без дедлайна. Полный прогон: 74/74 passed (59 существовавших + 15 новых).
Frontend: +8 тестов (отсчёт, предупреждение один раз, продление, истечение, устаревший ответ, Accepted без таймера, серверный дедлайн при возврате, опрос). 28/28 passed, node --check чистый.
EF: has-pending-model-changes — изменений модели нет; миграция вручную проверена на непустой БД (старая Assigned получила +10 минут, Queued — без срока).
Не выполнялись: Docker Compose прогон и нагрузочные проверки (в окружении нет Docker); «реплики» тестировались как независимые экземпляры сервисов/DbContext поверх одного PostgreSQL.
Честное ограничение: освобождение срабатывает с гранулярностью периода восстановления (по умолчанию 30 с), а если свободен только тот же проверяющий, диспетчер может назначить ему работу снова с новым дедлайном — в момент освобождения она корректно находится в очереди.


20m 11s | 54 minutes ago