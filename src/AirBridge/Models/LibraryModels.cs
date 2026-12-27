using System.Collections.Generic;

namespace AirBridge.Models;

public sealed class LibraryRootDto
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public bool Exists { get; init; }
}

public sealed class LibraryEntryDto
{
    public string Name { get; init; } = string.Empty;
    public string RelativePath { get; init; } = string.Empty;
    public bool IsDirectory { get; init; }
    public long SizeBytes { get; init; }
    public long ModifiedUnixMs { get; init; }
    public string MimeType { get; init; } = "application/octet-stream";
    public bool CanPreview { get; init; }
    public bool IsThumbImage { get; init; }
}

public sealed class LibraryBrowseResultDto
{
    public string RootId { get; init; } = string.Empty;
    public string RootName { get; init; } = string.Empty;
    public string CurrentPath { get; init; } = string.Empty;
    public string SearchQuery { get; init; } = string.Empty;
    public bool Truncated { get; init; }
    public List<LibraryEntryDto> Entries { get; init; } = new();
}
