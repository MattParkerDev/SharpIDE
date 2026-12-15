using Microsoft.Extensions.Logging;
using NuGet.Versioning;
using SharpIDE.Application.Features.Build;
using SharpIDE.Application.Features.Evaluation;
using SharpIDE.Application.Features.SolutionDiscovery;
using SharpIDE.MsBuildHost.Contracts;

namespace SharpIDE.Application.Features.Nuget;

/// A package added to the project, or moved to Version where it references it already - or removed from it when Version is null
public sealed record PackageReferenceChange(SharpIdeProjectModel Project, string PackageId, NuGetVersion? Version)
{
	public bool IsRemove => Version is null;
}

public sealed record PackageReferenceChangeResult(PackageReferenceChange Change, bool Success, string? Error, IReadOnlyList<string> Errors);

/// Adds, updates and removes projects' package references. SharpIDE.MsBuildHost writes the files where each project's evaluation keeps the version, then restores the solution once,
/// putting back the changes restore fails on. The changed projects are then re-evaluated, so they are current by the time this returns.
public class PackageReferenceService(BuildService buildService, ProjectEvaluationService projectEvaluationService, ILogger<PackageReferenceService> logger)
{
	private readonly BuildService _buildService = buildService;
	private readonly ProjectEvaluationService _projectEvaluationService = projectEvaluationService;
	private readonly ILogger<PackageReferenceService> _logger = logger;

	/// Makes the changes together, with one restore. Returns how each went, in the order given.
	public async Task<IReadOnlyList<PackageReferenceChangeResult>> ChangeAsync(IReadOnlyList<PackageReferenceChange> changes, CancellationToken cancellationToken = default)
	{
		using var _ = SharpIdeOtel.Source.StartActivity($"{nameof(PackageReferenceService)}.{nameof(ChangeAsync)}");
		if (changes.Count is 0) return [];
		if (_projectEvaluationService.SolutionModel is not { } solutionModel) return Failed(changes, "No solution is open");

		PackageReferenceBatchResultDto result;
		try
		{
			var changeDtos = changes.Select(c => new PackageReferenceChangeDto(c.Project.FilePath, c.PackageId, c.Version?.ToNormalizedString())).ToList();
			result = await _buildService.ChangePackageReferencesAsync(solutionModel.FilePath, changeDtos, cancellationToken).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Changing {ChangeCount} package references failed", changes.Count);
			return Failed(changes, ex.Message);
		}

		var results = changes.Zip(result.Outcomes, (change, outcome) => new PackageReferenceChangeResult(change, outcome.Success, outcome.Error, outcome.Errors)).ToList();
		foreach (var changeResult in results)
		{
			var (change, success, error, _) = changeResult;
			var description = change.IsRemove ? $"Remove {change.PackageId}" : $"Install {change.PackageId} {change.Version!.ToNormalizedString()}";
			if (success) _logger.LogInformation("{Description} in {Project}", description, change.Project.Name.Value);
			else _logger.LogWarning("{Description} in {Project} failed: {Error}", description, change.Project.Name.Value, error);
		}
		if (result.ChangedFiles.Count > 0) _logger.LogInformation("Package reference changes wrote {Files}", string.Join(", ", result.ChangedFiles.Select(Path.GetFileName)));

		// The host's evaluations still hold the files as they were - and where a change was put back, the files may have been put back over a change made meanwhile
		if (result.ChangedFiles.Count > 0)
		{
			await _projectEvaluationService.ReloadForChangedFilesAsync([.. result.ChangedFiles, .. changes.Select(c => c.Project.FilePath).Distinct()], CancellationToken.None).ConfigureAwait(false);
		}
		return results;
	}

	private static List<PackageReferenceChangeResult> Failed(IReadOnlyList<PackageReferenceChange> changes, string error)
		=> changes.Select(c => new PackageReferenceChangeResult(c, false, error, [])).ToList();
}
