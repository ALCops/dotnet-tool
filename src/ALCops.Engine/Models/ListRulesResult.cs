using System.Text.Json.Serialization;

namespace ALCops.Engine.Models;

/// <summary>
/// Success result of <c>list_rules</c>: a <see cref="CompactRuleList"/>, or a <see cref="VerboseRuleList"/> when the
/// full metadata was asked for. Serialized as the one it is, without a type discriminator.
/// </summary>
[JsonDerivedType(typeof(CompactRuleList))]
[JsonDerivedType(typeof(VerboseRuleList))]
internal abstract record ListRulesResult;

/// <summary>The rules by ID, with only what identifies them.</summary>
/// <param name="Rules">The rules, ordered by ID.</param>
/// <param name="Warnings">The analyzers that could not be loaded; null when all could.</param>
internal sealed record CompactRuleList(
    IReadOnlyList<RuleSummary> Rules, IReadOnlyList<string>? Warnings) : ListRulesResult;

/// <summary>The rules by ID, with their full metadata.</summary>
/// <param name="Rules">The rules, ordered by ID.</param>
/// <param name="Warnings">The analyzers that could not be loaded; null when all could.</param>
internal sealed record VerboseRuleList(
    IReadOnlyList<RuleInfo> Rules, IReadOnlyList<string>? Warnings) : ListRulesResult;

/// <summary>One rule of a <see cref="CompactRuleList"/>.</summary>
internal sealed record RuleSummary(string Id, string Title, string Cop);
