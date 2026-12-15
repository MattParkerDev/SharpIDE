using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Classification;
using Microsoft.CodeAnalysis.Text;
using Microsoft.Extensions.Logging;

namespace SharpIDE.Application.Features.Analysis;

/// <summary>A classified range in a document's own coordinates. May span multiple lines.</summary>
public readonly record struct SharpIdeClassifiedTextSpan(TextSpan TextSpan, SharpIdeClassification Classification, SharpIdeClassificationModifiers Modifiers);

/// <summary>
/// Shared C# classification, mirroring Roslyn's LSP semantic tokens (SemanticTokensHelpers.ComputeSemanticTokensDataAsync).
/// </summary>
public static class SharpIdeClassifier
{
	private static readonly ConcurrentDictionary<string, byte> _reportedUnknownClassifications = new(StringComparer.Ordinal);

	/// <summary>
	/// Classifies <paramref name="spans"/> (sorted, non-intersecting) of <paramref name="document"/>, merging syntactic, semantic and embedded language classifications.
	/// The result is sorted and non-overlapping, with additive classifications (e.g. static) folded into <see cref="SharpIdeClassifiedTextSpan.Modifiers"/>.
	/// Unclassified regions ('text') are omitted.
	/// </summary>
	public static async Task<List<SharpIdeClassifiedTextSpan>> GetClassifiedSpansAsync(Document document, ImmutableArray<TextSpan> spans, ILogger? logger, CancellationToken cancellationToken)
	{
		var result = new List<SharpIdeClassifiedTextSpan>();
		if (spans.IsEmpty) return result;

		using var _ = Classifier.GetPooledList(out var classifiedSpans);
		await ClassifierHelper.AddClassifiedSpansAsync(classifiedSpans, document, spans, ClassificationOptions.Default, includeAdditiveSpans: true, cancellationToken);

		// Spans are sorted by start only, so additive spans may come before or after the span they decorate
		classifiedSpans.Sort(static (a, b) => a.TextSpan.CompareTo(b.TextSpan));

		// Spans that only have additive classifications, e.g. the name in an [Obsolete] declaration, see below
		List<(TextSpan TextSpan, SharpIdeClassificationModifiers Modifiers)>? modifierOnlySpans = null;

		var index = 0;
		while (index < classifiedSpans.Count)
		{
			var textSpan = classifiedSpans[index].TextSpan;
			var classification = SharpIdeClassification.Text;
			var modifiers = SharpIdeClassificationModifiers.None;

			// Multiple classifications for the same span are combined into one: the main classification plus modifiers
			for (; index < classifiedSpans.Count && classifiedSpans[index].TextSpan == textSpan; index++)
			{
				var classificationTypeName = classifiedSpans[index].ClassificationType;
				if (SharpIdeClassifications.TryGetModifier(classificationTypeName, out var modifier))
				{
					modifiers |= modifier;
					continue;
				}

				classification = GetClassification(classificationTypeName, logger);
			}

			if (textSpan.IsEmpty) continue;
			if (classification is SharpIdeClassification.Text)
			{
				if (modifiers is not SharpIdeClassificationModifiers.None) (modifierOnlySpans ??= []).Add((textSpan, modifiers));
				continue;
			}
			result.Add(new SharpIdeClassifiedTextSpan(textSpan, classification, modifiers));
		}

		if (modifierOnlySpans is not null)
		{
			await AddSyntacticClassificationsForModifierOnlySpansAsync(document, modifierOnlySpans, result, logger, cancellationToken);
		}

		return result;
	}

	/// <summary>
	/// Works around ClassifierHelper's merge, where a semantic span replaces any syntactic span it overlaps, even when the semantic span is additive.
	/// Declaration names (e.g. of a class or method) are classified syntactically, so when the semantic classifier adds 'obsolete symbol' to one,
	/// its 'class name'/'method name' is lost and only the additive classification remains. This restores the syntactic classification for such spans.
	/// </summary>
	private static async Task AddSyntacticClassificationsForModifierOnlySpansAsync(Document document, List<(TextSpan TextSpan, SharpIdeClassificationModifiers Modifiers)> modifierOnlySpans, List<SharpIdeClassifiedTextSpan> result, ILogger? logger, CancellationToken cancellationToken)
	{
		var classificationService = document.Project.Services.GetService<IClassificationService>();
		if (classificationService is null) return;

		using var _ = Classifier.GetPooledList(out var syntacticSpans);
		await classificationService.AddSyntacticClassificationsAsync(document, modifierOnlySpans.Select(s => s.TextSpan).ToImmutableArray(), syntacticSpans, cancellationToken);

		var modifiersBySpan = modifierOnlySpans.ToDictionary(s => s.TextSpan, s => s.Modifiers);
		var added = false;
		foreach (var syntacticSpan in syntacticSpans)
		{
			if (modifiersBySpan.TryGetValue(syntacticSpan.TextSpan, out var modifiers) is false) continue;
			if (SharpIdeClassifications.TryGetModifier(syntacticSpan.ClassificationType, out var _)) continue;

			var classification = GetClassification(syntacticSpan.ClassificationType, logger);
			if (classification is SharpIdeClassification.Text) continue;

			result.Add(new SharpIdeClassifiedTextSpan(syntacticSpan.TextSpan, classification, modifiers));
			modifiersBySpan.Remove(syntacticSpan.TextSpan);
			added = true;
		}

		if (added) result.Sort(static (a, b) => a.TextSpan.CompareTo(b.TextSpan));
	}

	private static SharpIdeClassification GetClassification(string classificationTypeName, ILogger? logger)
	{
		var classification = SharpIdeClassifications.FromName(classificationTypeName);
		if (classification is SharpIdeClassification.Unknown && _reportedUnknownClassifications.TryAdd(classificationTypeName, 0))
		{
			logger?.LogWarning("Unhandled classification type '{ClassificationType}'", classificationTypeName);
		}
		return classification;
	}

	/// <summary>
	/// Adds <paramref name="span"/> to <paramref name="result"/> as one <see cref="SharpIdeClassifiedSpan"/> per line it covers, excluding line breaks.
	/// </summary>
	public static void AddSingleLineSpans(SourceText text, SharpIdeClassifiedTextSpan span, List<SharpIdeClassifiedSpan> result)
	{
		var lines = text.Lines;
		var startLine = lines.GetLineFromPosition(span.TextSpan.Start).LineNumber;
		var endLine = lines.GetLineFromPosition(span.TextSpan.End).LineNumber;

		for (var lineNumber = startLine; lineNumber <= endLine; lineNumber++)
		{
			var line = lines[lineNumber];
			var start = Math.Max(span.TextSpan.Start, line.Start);
			var end = Math.Min(span.TextSpan.End, line.End);
			if (end <= start) continue;

			result.Add(new SharpIdeClassifiedSpan(lineNumber, start - line.Start, end - start, span.Classification, span.Modifiers));
		}
	}

	public static ImmutableArray<SharpIdeClassifiedSpan> ToSingleLineSpans(SourceText text, IEnumerable<SharpIdeClassifiedTextSpan> spans)
	{
		var result = new List<SharpIdeClassifiedSpan>();
		foreach (var span in spans)
		{
			AddSingleLineSpans(text, span, result);
		}
		return [.. result];
	}
}
