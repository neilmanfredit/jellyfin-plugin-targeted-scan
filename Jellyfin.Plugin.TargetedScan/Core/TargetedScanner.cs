using System.Diagnostics;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.TargetedScan.Core;

public enum ScanAction
{
    Added,
    Refreshed,
    Removed,
    Ignored,
    NotInLibrary,
    FallbackToMonitor,
    Failed,
}

public sealed record ScanResult(ScanAction Action, string Detail, string? ItemName = null);

/// <summary>
/// Handles one changed path. The expensive case in Jellyfin is a brand-new film or series:
/// its folder is not yet an item, so the core library monitor refreshes the nearest known
/// item, which is the whole library folder, and re-validates every entry in it. This class
/// resolves and adds just the new folder instead. Changes inside an already-known item
/// (a new episode in an existing series) are handed to that item's own refresh, which is
/// what the core does and is already cheap.
/// </summary>
public sealed class TargetedScanner
{
    private readonly ILibraryManager _libraryManager;
    private readonly ILibraryMonitor _libraryMonitor;
    private readonly IFileSystem _fileSystem;
    private readonly IProviderManager _providerManager;
    private readonly ILogger<TargetedScanner> _logger;

    public TargetedScanner(
        ILibraryManager libraryManager,
        ILibraryMonitor libraryMonitor,
        IFileSystem fileSystem,
        IProviderManager providerManager,
        ILogger<TargetedScanner> logger)
    {
        _libraryManager = libraryManager;
        _libraryMonitor = libraryMonitor;
        _fileSystem = fileSystem;
        _providerManager = providerManager;
        _logger = logger;
    }

    /// <summary>
    /// Queues a full metadata and image refresh that only fills what is missing. An upgrade from
    /// Sonarr/Radarr rewrites the .nfo and artwork around the moment it notifies us, so the first
    /// refresh of a re-added item can find neither and leaves it unidentified; later default
    /// refreshes never look it up again. The queued refresh runs after the server's refresh queue
    /// delay, when the files are back, and never replaces existing metadata or images.
    /// </summary>
    private void QueueFillMissing(BaseItem item)
    {
        var options = new MetadataRefreshOptions(new DirectoryService(_fileSystem))
        {
            MetadataRefreshMode = MetadataRefreshMode.FullRefresh,
            ImageRefreshMode = MetadataRefreshMode.FullRefresh,
            ReplaceAllMetadata = false,
            ReplaceAllImages = false,
        };
        _providerManager.QueueRefresh(item.Id, options, RefreshPriority.Normal);
    }

    public async Task<ScanResult> ProcessAsync(string path, bool fallbackToMonitor, CancellationToken cancellationToken)
        => await ProcessAsync(path, fallbackToMonitor, true, cancellationToken).ConfigureAwait(false);

    public async Task<ScanResult> ProcessAsync(string path, bool fallbackToMonitor, bool removeMissing, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var result = await ProcessCoreAsync(path, removeMissing, cancellationToken).ConfigureAwait(false);
            if (result.Action == ScanAction.NotInLibrary && fallbackToMonitor && PathTools.IsAcceptable(path))
            {
                _libraryMonitor.ReportFileSystemChanged(path);
                result = result with { Action = ScanAction.FallbackToMonitor };
            }

            _logger.LogInformation(
                "Targeted Scan: {Action} {Item} for {Path} in {Ms} ms ({Detail})",
                result.Action,
                result.ItemName ?? "-",
                path,
                sw.ElapsedMilliseconds,
                result.Detail);
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Targeted Scan: failed for {Path}", path);
            if (fallbackToMonitor && PathTools.IsAcceptable(path))
            {
                _libraryMonitor.ReportFileSystemChanged(path);
                return new ScanResult(ScanAction.FallbackToMonitor, "error, handed to library monitor: " + ex.Message);
            }

            return new ScanResult(ScanAction.Failed, ex.Message);
        }
    }

    private async Task<ScanResult> ProcessCoreAsync(string path, bool removeMissing, CancellationToken cancellationToken)
    {
        if (!PathTools.IsAcceptable(path))
        {
            return new ScanResult(ScanAction.Ignored, "path rejected (relative, or contains . or .. segments)");
        }

        var locations = _libraryManager.GetVirtualFolders()
            .SelectMany(v => v.Locations ?? [])
            .Select(PathTools.Normalize)
            .Where(l => l.Length > 0)
            .ToList();

        var root = PathTools.FindLibraryRoot(path, locations);
        if (root is null)
        {
            return new ScanResult(ScanAction.NotInLibrary, "path is not inside any library folder");
        }

        // 1. The nearest already-known item below the library root: refresh just that item.
        foreach (var candidate in PathTools.SelfAndAncestors(path))
        {
            if (candidate.Length <= root.Length)
            {
                break;
            }

            var known = _libraryManager.FindByPath(candidate, null);

            // An item whose file or folder is gone (deleted, or replaced by an upgrade) cannot
            // refresh itself; keep walking up so its parent, or step 2, removes it.
            if (known is not null && (File.Exists(candidate) || Directory.Exists(candidate)))
            {
                known.ChangedExternally();
                return new ScanResult(ScanAction.Refreshed, "refresh queued for existing item", known.Name);
            }
        }

        // 2. Nothing known below the root: the change is a new (or replaced/removed) entry
        //    directly under the library folder. Handle only that entry.
        var child = PathTools.ChildUnder(path, root);
        if (child is null)
        {
            return new ScanResult(ScanAction.NotInLibrary, "path is a library root; leaving it to a normal scan");
        }

        if (_libraryManager.FindByPath(root, true) is not Folder rootFolder)
        {
            return new ScanResult(ScanAction.NotInLibrary, "library folder " + root + " has no item yet");
        }

        var existing = rootFolder.Children
            .Where(c => !string.IsNullOrEmpty(c.Path) && PathTools.IsSameOrUnder(c.Path, child))
            .ToList();

        var info = _fileSystem.GetFileSystemInfo(child);
        if (!info.Exists)
        {
            return removeMissing
                ? RemoveMissing(rootFolder, root, existing)
                : new ScanResult(ScanAction.Ignored, "path is gone; removal is turned off, leaving it to the library scan");
        }

        var directoryService = new DirectoryService(_fileSystem);
        var libraryOptions = _libraryManager.GetLibraryOptions(rootFolder);
        var collectionType = _libraryManager.GetContentType(rootFolder) ?? _libraryManager.GetInheritedContentType(rootFolder);
        var resolved = _libraryManager
            .ResolvePaths([info], directoryService, rootFolder, libraryOptions, collectionType)
            .FirstOrDefault();

        if (resolved is null)
        {
            return new ScanResult(ScanAction.Ignored, "Jellyfin does not treat this path as media");
        }

        var refreshOptions = new MetadataRefreshOptions(directoryService);
        var same = existing.FirstOrDefault(e => e.Id.Equals(resolved.Id));
        if (removeMissing)
        {
            RemoveStale(rootFolder, existing.Where(e => same is null || !e.Id.Equals(same.Id)));
        }

        if (same is not null)
        {
            same.ChangedExternally();
            QueueFillMissing(same);
            return new ScanResult(ScanAction.Refreshed, "refresh queued for existing item", same.Name);
        }

        // A scheduled library scan may have added the same item (IDs are derived from the path)
        // while this one was being resolved: refresh it rather than create it twice.
        if (_libraryManager.GetItemById(resolved.Id) is { } raced)
        {
            raced.ChangedExternally();
            QueueFillMissing(raced);
            return new ScanResult(ScanAction.Refreshed, "already added by another scan; refresh queued", raced.Name);
        }

        _libraryManager.CreateItems([resolved], rootFolder, cancellationToken);
        await resolved.RefreshMetadata(refreshOptions, cancellationToken).ConfigureAwait(false);
        if (resolved is Folder folder)
        {
            await folder.ValidateChildren(new Progress<double>(), refreshOptions, true, false, cancellationToken).ConfigureAwait(false);
        }

        QueueFillMissing(resolved);

        return new ScanResult(ScanAction.Added, "added to " + root, resolved.Name);
    }

    /// <summary>Removes items for an entry whose folder/file is gone, unless the library folder itself looks offline.</summary>
    private ScanResult RemoveMissing(Folder rootFolder, string root, List<BaseItem> existing)
    {
        if (existing.Count == 0)
        {
            return new ScanResult(ScanAction.Ignored, "path does not exist and nothing is in the library for it");
        }

        // Never remove anything if the library folder is unavailable (unmounted share, network outage).
        if (!Directory.Exists(root) || !Directory.EnumerateFileSystemEntries(root).Any())
        {
            return new ScanResult(ScanAction.Ignored, "library folder is missing or empty; not removing anything");
        }

        RemoveStale(rootFolder, existing);
        return new ScanResult(ScanAction.Removed, $"removed {existing.Count} item(s) whose files are gone", existing[0].Name);
    }

    /// <summary>Deletes library entries (never files) whose path no longer exists on disk.</summary>
    private void RemoveStale(Folder rootFolder, IEnumerable<BaseItem> candidates)
    {
        foreach (var item in candidates)
        {
            if (File.Exists(item.Path) || Directory.Exists(item.Path))
            {
                continue;
            }

            _logger.LogInformation("Targeted Scan: removing {Item} [{Id}] ({Path}); its file is gone", item.Name, item.Id, item.Path);
            _libraryManager.DeleteItem(item, new DeleteOptions { DeleteFileLocation = false }, rootFolder, false);
        }
    }
}
