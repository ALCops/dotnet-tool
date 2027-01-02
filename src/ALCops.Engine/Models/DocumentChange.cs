namespace ALCops.Engine.Models;

/// <summary>One file a code fix changes: its full text before and after the fix.</summary>
internal record DocumentChange(string FilePath, string OriginalContent, string ModifiedContent);
