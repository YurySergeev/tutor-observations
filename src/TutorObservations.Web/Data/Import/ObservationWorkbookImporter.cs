using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TutorObservations.Web.Data.Audit;

namespace TutorObservations.Web.Data.Import;

public sealed record ImportResult(ImportPlan Plan, bool Saved);

public class ImportBlockedException(string message) : Exception(message);

// Writes an import plan to the database in one transaction: either everything is saved or nothing is.
public sealed class ObservationWorkbookImporter(IDbContextFactory<ApplicationDbContext> dbFactory, AuditLog audit)
{
    // replace: delete all existing tutors, PAs, observations, forms, locations and semesters first.
    // dryRun:  run every step, including the database constraints, then roll back.
    public async Task<ImportResult> ImportAsync(
        ParsedWorkbook parsed, ImportOptions options, bool replace, bool dryRun, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // The SQL Server provider retries transient failures; a manual transaction has to run
        // inside its execution strategy so a retry repeats the whole unit of work.
        var strategy = db.Database.CreateExecutionStrategy();
        try
        {
            return await ImportInStrategyAsync(db, strategy, parsed, options, replace, dryRun, ct);
        }
        catch (ImportBlockedException ex) when (!dryRun)
        {
            // Written once the transaction is over, in a context of its own.
            await audit.RecordAsync(new AuditRecord(AuditActions.WorkbookImport,
                $"Workbook for {options.SemesterName}: {ex.Message}", AuditOutcome.Refused, "Import"), ct: ct);
            throw;
        }
    }

    private async Task<ImportResult> ImportInStrategyAsync(ApplicationDbContext db, IExecutionStrategy strategy,
        ParsedWorkbook parsed, ImportOptions options, bool replace, bool dryRun, CancellationToken ct)
    {
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            var plan = ImportPlanBuilder.Build(parsed, options); // fresh entities on every attempt
            if (plan.Report.HasErrors)
            {
                return new ImportResult(plan, Saved: false);
            }

            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var hasData = await db.Tutors.AnyAsync(ct) || await db.Observations.AnyAsync(ct)
                || await db.ProgramAssistants.AnyAsync(ct) || await db.Semesters.AnyAsync(ct);
            if (hasData)
            {
                if (!replace)
                {
                    throw new ImportBlockedException(
                        "The database already has tutor or observation data. Re-run with --replace to delete it and load the workbook again.");
                }

                await db.ObservationForms.ExecuteDeleteAsync(ct);
                await db.Observations.ExecuteDeleteAsync(ct);
                await db.SemesterTutors.ExecuteDeleteAsync(ct);
                await db.Tutors.ExecuteDeleteAsync(ct);
                await db.ProgramAssistants.ExecuteDeleteAsync(ct);
                await db.Locations.ExecuteDeleteAsync(ct);
                await db.Semesters.ExecuteDeleteAsync(ct);
            }

            db.Semesters.Add(plan.Semester);
            db.Locations.AddRange(plan.Locations);
            db.ProgramAssistants.AddRange(plan.ProgramAssistants);
            db.Tutors.AddRange(plan.Tutors); // observations are attached to their tutors
            // The workbook is one semester's tracking tab: everyone on it is on that semester's roster.
            db.SemesterTutors.AddRange(plan.Tutors.Select(t => new SemesterTutor { Semester = plan.Semester, Tutor = t }));

            // A dry run rolls back, and this entry with it: nothing changed, so nothing is recorded.
            var observations = plan.Observations.Count();
            await audit.AddAsync(db, new AuditRecord(AuditActions.WorkbookImport,
                $"Imported the workbook for {plan.Semester.Name}: {plan.Tutors.Count} tutors, "
                + $"{plan.ProgramAssistants.Count} PAs, {observations} observations"
                + (hasData ? " (replaced the existing data)" : ""),
                EntityType: "Import",
                Details: new
                {
                    Semester = plan.Semester.Name,
                    Tutors = plan.Tutors.Count,
                    ProgramAssistants = plan.ProgramAssistants.Count,
                    Observations = observations,
                    Locations = plan.Locations.Count,
                    Replaced = hasData,
                }));
            await db.SaveChangesAsync(ct);

            if (dryRun)
            {
                await tx.RollbackAsync(ct);
                return new ImportResult(plan, Saved: false);
            }

            await tx.CommitAsync(ct);
            return new ImportResult(plan, Saved: true);
        });
    }
}
