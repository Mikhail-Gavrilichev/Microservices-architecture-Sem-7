using CheckingService.Data;
using CheckingService.Models;
using CheckingService.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CheckingService.Controllers;

[ApiController]
[Route("api/results")]
public class ResultsController(AppDbContext db, CheckingWorkflow workflow) : ControllerBase
{
    private static object View(CheckResult x) => new
    {
        x.Id, x.CheckRequestId, x.CheckRequest.SubmissionId, x.IsCorrect,
        x.PointsAwarded, x.Comment, x.CreatedAt
    };

    private async Task RepairLegacyPoints(List<CheckResult> results)
    {
        var pointsByTask = new Dictionary<int, int>();
        foreach (var result in results)
        {
            var submission = result.CheckRequest.Submission;
            if (submission.TaskPointsCaptured) continue;
            if (!pointsByTask.TryGetValue(submission.TaskId, out var points))
            {
                points = await workflow.TaskPointsForTask(submission.TaskId);
                pointsByTask.Add(submission.TaskId, points);
            }
            submission.TaskPoints = points;
            submission.TaskPointsCaptured = true;
            result.PointsAwarded = result.IsCorrect ? points : 0;
        }
        if (pointsByTask.Count > 0) await db.SaveChangesAsync();
    }

    [HttpGet]
    public async Task<IActionResult> List()
    {
        var results = await db.CheckResults.Include(x => x.CheckRequest).ThenInclude(x => x.Submission)
            .OrderByDescending(x => x.Id).ToListAsync();
        await RepairLegacyPoints(results);
        return Ok(results.Select(View));
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        var result = await db.CheckResults.Include(x => x.CheckRequest).ThenInclude(x => x.Submission)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (result == null) return NotFound(new { error = "Результат не найден." });
        await RepairLegacyPoints([result]);
        return Ok(View(result));
    }
}
