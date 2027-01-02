using System.Collections.Immutable;
using ALCops.Engine.Services;
using Microsoft.Dynamics.Nav.CodeAnalysis.CodeActions;
using Microsoft.Dynamics.Nav.CodeAnalysis.CodeFixes;
using Microsoft.Dynamics.Nav.CodeAnalysis.Diagnostics;
using Microsoft.Dynamics.Nav.CodeAnalysis.Text;
using Microsoft.Dynamics.Nav.CodeAnalysis.Workspaces;

namespace ALCops.Mcp.Tests;

/// <summary>Wraps a real provider, optionally hiding its analyzers or replacing its fix providers.</summary>
internal sealed class DecoratedProvider(
    IAnalyzerProvider inner,
    bool hideAnalyzers = false,
    ImmutableArray<CodeFixProvider>? fixProviders = null) : IAnalyzerProvider
{
    public ImmutableArray<DiagnosticAnalyzer> GetAllAnalyzers() => hideAnalyzers ? [] : inner.GetAllAnalyzers();
    public ImmutableArray<CodeFixProvider> GetAllCodeFixProviders() => fixProviders ?? inner.GetAllCodeFixProviders();
    public ImmutableArray<CodeFixProvider> GetCodeFixProvidersForDiagnostic(string diagnosticId) =>
        fixProviders ?? inner.GetCodeFixProvidersForDiagnostic(diagnosticId);
    public ImmutableDictionary<string, DiagnosticDescriptor> GetAllDescriptors() => inner.GetAllDescriptors();
    public string GetCopName(string diagnosticId) => inner.GetCopName(diagnosticId);
    public bool HasCodeFix(string diagnosticId) => inner.HasCodeFix(diagnosticId);

    /// <summary>
    /// The analyzer-resolution delegate the operations' <c>RunAsync</c> seam takes: resolves the project's
    /// real analyzers, then replaces their fix providers with <paramref name="fixProviders"/>.
    /// </summary>
    public static Func<string, IReadOnlyList<string>?, CancellationToken, Task<IAnalyzerProvider>> Resolving(
        ProjectAnalyzerResolver resolver, params CodeFixProvider[] fixProviders) =>
        async (path, specs, ct) => new DecoratedProvider(
            await resolver.ResolveAsync(path, specs, ct), fixProviders: [.. fixProviders]);
}

/// <summary>
/// A test-only LC0020 fix (no ALCops provider edits a second document): removes the line holding the
/// redundant <c>ApplicationArea = All;</c> and appends a comment to a second document,
/// <paramref name="secondFileName"/>, in whichever loaded project that is. Registers no <see cref="FixAllProvider"/>, so apply_fix_all
/// takes the iterative fallback.
/// </summary>
internal sealed class TwoDocumentFixProvider(string secondFileName) : CodeFixProvider
{
    public const string Key = "two-docs";
    public const string Comment = "// touched by two-docs";

    public override ImmutableArray<string> FixableDiagnosticIds => ["LC0020"];

    public override Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var document = context.Document;
        var span = context.Span;
        context.RegisterCodeFix(
            CodeAction.Create("Remove and touch a second file", async ct =>
            {
                var text = await document.GetTextAsync(ct);
                var lineSpan = text.Lines.GetLineFromPosition(span.Start).SpanIncludingLineBreak;
                var solution = document.Project.Solution
                    .WithDocumentText(document.Id, text.WithChanges(new TextChange(lineSpan, "")));

                var second = solution.Projects.SelectMany(p => p.Documents)
                    .Single(d => Path.GetFileName(d.FilePath) == secondFileName);
                var secondText = (await second.GetTextAsync(ct)).ToString();
                return solution.WithDocumentText(second.Id, SourceText.From(secondText + Comment + "\n"));
            }, Key),
            context.Diagnostics[0]);
        return Task.CompletedTask;
    }
}

/// <summary>
/// A test-only LC0020 fix that removes the line of the occurrence. Its <see cref="FixAllProvider"/> works per
/// document and removes the line of every diagnostic it is given for that document, as the ALCops providers
/// that do not use the batch fixer do.
/// </summary>
internal sealed class PerDocumentFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => ["LC0020"];

    public override Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        context.RegisterCodeFix(
            CodeAction.Create("Remove the line", async ct =>
                (await RemoveLinesAsync(context.Document, [context.Diagnostics[0]], ct)).Project.Solution, "per-doc"),
            context.Diagnostics[0]);
        return Task.CompletedTask;
    }

    public override FixAllProvider GetFixAllProvider() => FixAllProvider.Create(async (context, document, _) =>
        await RemoveLinesAsync(document, await context.GetDocumentDiagnosticsAsync(document), context.CancellationToken));

    private static async Task<Document> RemoveLinesAsync(
        Document document, ImmutableArray<Diagnostic> diagnostics, CancellationToken ct)
    {
        var text = await document.GetTextAsync(ct);
        return document.WithText(text.WithChanges(diagnostics
            .Select(d => text.Lines.GetLineFromPosition(d.Location.SourceSpan.Start).SpanIncludingLineBreak)
            .Distinct()
            .OrderBy(span => span.Start)
            .Select(span => new TextChange(span, ""))));
    }
}

/// <summary>
/// The real fix of <paramref name="inner"/>, with <paramref name="interruption"/> run to its end between
/// the choice of the fix and the fix-all: the moment another tool call can change the shared workspace.
/// </summary>
internal sealed class InterruptedFixProvider(CodeFixProvider inner, Func<Task> interruption) : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => inner.FixableDiagnosticIds;

    public override Task RegisterCodeFixesAsync(CodeFixContext context) => inner.RegisterCodeFixesAsync(context);

    public override FixAllProvider? GetFixAllProvider()
    {
        Task.Run(interruption).GetAwaiter().GetResult();
        return inner.GetFixAllProvider();
    }
}

/// <summary>A test-only LC0020 fix that adds a new document, which the server cannot apply.</summary>
internal sealed class AddDocumentFixProvider : CodeFixProvider
{
    public const string NewFileName = "Added.al";

    public override ImmutableArray<string> FixableDiagnosticIds => ["LC0020"];

    public override Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var document = context.Document;
        context.RegisterCodeFix(
            CodeAction.Create("Add a file", ct =>
            {
                var path = Path.Combine(Path.GetDirectoryName(document.FilePath)!, NewFileName);
                var solution = document.Project.Solution.AddDocument(
                    DocumentId.CreateNewId(document.Project.Id), NewFileName, "codeunit 50199 Added { }", filePath: path);
                return Task.FromResult(solution);
            }, "add-doc"),
            context.Diagnostics[0]);
        return Task.CompletedTask;
    }
}
