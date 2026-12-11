namespace HavenOS.Files.Browsing;

/// <summary>How a specialised browser wrapper presents the shared Files browser.</summary>
public enum FileBrowserPresentation
{
	Compact,
	Full
}

public enum FileBrowserViewMode
{
	List,
	Grid
}

public enum FileBrowserSortKey
{
	Name,
	Kind,
	Size,
	Modified
}

/// <summary>One navigation destination a wrapper contributes to the shared browser.
/// The wrapper decides which destinations are relevant; the foundation never invents one.</summary>
public sealed record FileBrowserDestination(string Key, string Label, string IconKey);

/// <summary>The authorised context supplied by an embedding wrapper. The root is the only
/// resource boundary the browser may list, and relative paths are always confined to it.</summary>
public sealed record FileBrowserScope
{
	public FileBrowserScope(
		string appKey,
		string appTitle,
		string iconKey,
		string accentKey,
		string scopeLabel,
		string rootPath,
		FileBrowserPresentation presentation,
		IReadOnlyList<FileBrowserDestination>? destinations = null)
	{
		if (string.IsNullOrWhiteSpace(appKey)) throw new ArgumentException("A browser wrapper needs an app identity.", nameof(appKey));
		if (string.IsNullOrWhiteSpace(appTitle)) throw new ArgumentException("A browser wrapper needs an app title.", nameof(appTitle));
		if (string.IsNullOrWhiteSpace(scopeLabel)) throw new ArgumentException("A browser wrapper needs a scope label.", nameof(scopeLabel));
		if (string.IsNullOrWhiteSpace(rootPath) || !Path.IsPathFullyQualified(rootPath))
			throw new ArgumentException("A browser wrapper needs an absolute authorised root.", nameof(rootPath));
		if (rootPath.Contains('\0')) throw new ArgumentException("The authorised root is not a valid path.", nameof(rootPath));
		AppKey = appKey;
		AppTitle = appTitle;
		IconKey = iconKey;
		AccentKey = accentKey;
		ScopeLabel = scopeLabel;
		RootPath = Path.TrimEndingDirectorySeparator(rootPath);
		Presentation = presentation;
		Destinations = (destinations ?? Array.Empty<FileBrowserDestination>()).ToArray();
	}

	public string AppKey { get; }
	public string AppTitle { get; }
	public string IconKey { get; }
	public string AccentKey { get; }
	public string ScopeLabel { get; }
	public string RootPath { get; }
	public FileBrowserPresentation Presentation { get; }
	public IReadOnlyList<FileBrowserDestination> Destinations { get; }

	/// <summary>Normalises a wrapper-supplied project-relative path and refuses anything that
	/// could escape the authorised root. An empty string means the root itself.</summary>
	public string Normalize(string? relativePath)
	{
		if (string.IsNullOrWhiteSpace(relativePath)) return "";
		var value = relativePath.Replace('\\', '/').Trim();
		if (value.StartsWith('/') || Path.IsPathRooted(value))
			throw new InvalidDataException("A project path must stay relative to the authorised root.");
		if (value.IndexOf('\0') >= 0) throw new InvalidDataException("The project path contains an invalid character.");
		var segments = new List<string>();
		foreach (var segment in value.Split('/', StringSplitOptions.RemoveEmptyEntries))
		{
			if (segment == ".") continue;
			if (segment == "..") throw new InvalidDataException("A project path cannot leave the authorised root.");
			segments.Add(segment);
		}
		return string.Join('/', segments);
	}

	public string FullPath(string relativePath)
	{
		var normalized = Normalize(relativePath);
		var candidate = normalized.Length == 0 ? RootPath : Path.Combine(RootPath, normalized.Replace('/', Path.DirectorySeparatorChar));
		var relative = Path.GetRelativePath(RootPath, candidate);
		if (relative == ".") return RootPath;
		if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
			throw new InvalidDataException("The project path resolved outside the authorised root.");
		return candidate;
	}
}

/// <summary>A single file or folder row. Folders may be supplied explicitly so empty folders
/// remain visible, exactly as they are in the owning project.</summary>
public sealed record FileBrowserItem(
	string RelativePath,
	string Name,
	string KindKey,
	string KindLabel,
	string IconKey,
	long Bytes = 0,
	DateTimeOffset? Modified = null,
	bool IsFolder = false,
	bool IsGenerated = false,
	bool CanOpen = true,
	bool CanEdit = false,
	bool IsMainLevel = false,
	string? PreviewKey = null)
{
	public string Extension => IsFolder ? "" : Path.GetExtension(RelativePath).ToLowerInvariant();
}

public sealed record FileBrowserFolder(string Path, string Label, int Depth, bool IsRoot);

public sealed record FileBrowserBreadcrumb(string Label, string? Folder);

public sealed record FileBrowserCommand(
	string Id,
	string Label,
	string IconKey,
	bool Enabled,
	bool Destructive = false,
	string Group = "item");

/// <summary>Identifiers a wrapper can register with the shared action authority. Keeping them
/// here stops each specialised browser inventing a different spelling for the same command.</summary>
public static class FileBrowserCommandIds
{
	public const string Open = "file-browser.open";
	public const string Preview = "file-browser.preview";
	public const string Rename = "file-browser.rename";
	public const string Delete = "file-browser.delete";
	public const string CopyPath = "file-browser.copy-path";
	public const string Reveal = "file-browser.reveal";
	public const string NewFolder = "file-browser.new-folder";
	public const string Import = "file-browser.import";
	public const string SetMainLevel = "file-browser.set-main-level";
}

/// <summary>
/// Shared, storage-agnostic state for an embeddable project/asset browser. Files owns this
/// foundation; a specialised wrapper supplies its identity, authorised root, items and the
/// owning operations, then binds the same navigation, search, sort, selection and command
/// contracts. It deliberately performs no I/O and grants no access: every mutation still goes
/// through the wrapper's owning project/Files operation.
/// </summary>
public sealed class ScopedFileBrowser
{
	private readonly List<FileBrowserItem> _items = [];
	private readonly HashSet<string> _directories = new(StringComparer.Ordinal);
	private readonly List<string?> _history = [null];
	private int _historyIndex;
	private string? _selectedPath;

	public ScopedFileBrowser(FileBrowserScope scope)
	{
		Scope = scope ?? throw new ArgumentNullException(nameof(scope));
		ViewMode = scope.Presentation == FileBrowserPresentation.Compact ? FileBrowserViewMode.Grid : FileBrowserViewMode.List;
	}

	public FileBrowserScope Scope { get; }
	public IReadOnlyList<FileBrowserItem> Items => _items;
	public string? Folder { get; private set; }
	public string Query { get; private set; } = "";
	public FileBrowserSortKey SortKey { get; private set; } = FileBrowserSortKey.Name;
	public bool SortDescending { get; private set; }
	public bool ShowGenerated { get; private set; }
	public FileBrowserViewMode ViewMode { get; private set; }
	public string? KindFilter { get; private set; }
	public string? SelectedPath => _selectedPath;
	public bool CanGoUp => Folder is not null;
	public bool CanGoBack => _historyIndex > 0;
	public bool CanGoForward => _historyIndex < _history.Count - 1;
	public bool HasGenerated => _items.Any(item => item.IsGenerated);

	public event EventHandler? Changed;

	/// <summary>Replaces the snapshot from the owning project. Folder, query, filter, sort and
	/// selection are retained when they still exist, so a refresh never resets the user's place.</summary>
	public void SetItems(IEnumerable<FileBrowserItem> items, IEnumerable<string>? directories = null)
	{
		ArgumentNullException.ThrowIfNull(items);
		var validated = new List<FileBrowserItem>();
		var paths = new HashSet<string>(StringComparer.Ordinal);
		foreach (var item in items)
		{
			ArgumentNullException.ThrowIfNull(item);
			var path = Scope.Normalize(item.RelativePath);
			if (path.Length == 0) throw new InvalidDataException("A browser item cannot be the authorised root itself.");
			if (item.Name.Contains('\0')) throw new InvalidDataException("A browser item name is invalid.");
			if (!paths.Add(path))
				throw new InvalidDataException("Two browser items share the project identity " + path + ".");
			validated.Add(item with { RelativePath = path });
		}
		var folders = new HashSet<string>(StringComparer.Ordinal);
		foreach (var directory in directories ?? Array.Empty<string>())
		{
			var path = Scope.Normalize(directory);
			if (path.Length == 0) continue;
			folders.Add(path);
		}
		foreach (var item in validated.Where(item => item.IsFolder)) folders.Add(item.RelativePath);
		_items.Clear();
		_items.AddRange(validated);
		_directories.Clear();
		_directories.UnionWith(folders);
		if (_selectedPath is not null && !_items.Any(item => item.RelativePath == _selectedPath)
			&& !_directories.Contains(_selectedPath))
			_selectedPath = null;
		if (Folder is { Length: > 0 } folder && !_directories.Contains(folder))
			Folder = null;
		Changed?.Invoke(this, EventArgs.Empty);
	}

	public void SetDirectories(IEnumerable<string> directories)
	{
		ArgumentNullException.ThrowIfNull(directories);
		_directories.Clear();
		foreach (var directory in directories)
		{
			var path = Scope.Normalize(directory);
			if (path.Length > 0) _directories.Add(path);
		}
		foreach (var item in _items.Where(item => item.IsFolder)) _directories.Add(item.RelativePath);
		if (Folder is { Length: > 0 } folder && !_directories.Contains(folder)) Folder = null;
		Changed?.Invoke(this, EventArgs.Empty);
	}

	public void SetQuery(string? query)
	{
		var value = query?.Trim() ?? "";
		if (string.Equals(Query, value, StringComparison.Ordinal)) return;
		Query = value;
		Changed?.Invoke(this, EventArgs.Empty);
	}

	public void SetKindFilter(string? kindKey)
	{
		var value = string.IsNullOrWhiteSpace(kindKey) ? null : kindKey.Trim();
		if (string.Equals(KindFilter, value, StringComparison.Ordinal)) return;
		KindFilter = value;
		Changed?.Invoke(this, EventArgs.Empty);
	}

	public void SetSort(FileBrowserSortKey key, bool descending = false)
	{
		if (SortKey == key && SortDescending == descending) return;
		SortKey = key;
		SortDescending = descending;
		Changed?.Invoke(this, EventArgs.Empty);
	}

	public void SetShowGenerated(bool show)
	{
		if (ShowGenerated == show) return;
		ShowGenerated = show;
		if (!show && _selectedPath is { } selected
			&& _items.FirstOrDefault(item => item.RelativePath == selected) is { IsGenerated: true })
			_selectedPath = null;
		Changed?.Invoke(this, EventArgs.Empty);
	}

	public void SetViewMode(FileBrowserViewMode mode)
	{
		if (ViewMode == mode) return;
		ViewMode = mode;
		Changed?.Invoke(this, EventArgs.Empty);
	}

	/// <summary>Navigates to the authorised root (<see cref="string.Empty"/>), a known project
	/// folder, or all contents (<c>null</c>). Unknown or outside-root folders are refused.</summary>
	public void Navigate(string? folder)
	{
		if (folder is null) SetFolder(null, recordHistory: true);
		else
		{
			var normalized = Scope.Normalize(folder);
			if (normalized.Length > 0 && !_directories.Contains(normalized))
				throw new InvalidDataException("That folder is not part of the authorised project.");
			SetFolder(normalized, recordHistory: true);
		}
	}

	public bool GoUp()
	{
		if (Folder is null) return false;
		if (Folder.Length == 0) { Navigate(null); return true; }
		var slash = Folder.LastIndexOf('/');
		Navigate(slash < 0 ? "" : Folder[..slash]);
		return true;
	}

	public bool GoBack()
	{
		if (!CanGoBack) return false;
		_historyIndex--;
		SetFolder(_history[_historyIndex], recordHistory: false);
		return true;
	}

	public bool GoForward()
	{
		if (!CanGoForward) return false;
		_historyIndex++;
		SetFolder(_history[_historyIndex], recordHistory: false);
		return true;
	}

	/// <summary>Selection accepts an item or a folder currently visible in the snapshot.</summary>
	public void Select(string? relativePath)
	{
		if (relativePath is null) { SetSelection(null); return; }
		var path = Scope.Normalize(relativePath);
		if (!_items.Any(item => item.RelativePath == path) && !_directories.Contains(path))
			throw new InvalidDataException("Select an item that belongs to the authorised project.");
		SetSelection(path);
	}

	public FileBrowserItem? Item(string? relativePath)
	{
		if (relativePath is null) return null;
		var path = Scope.Normalize(relativePath);
		return _items.FirstOrDefault(item => item.RelativePath == path);
	}

	public IReadOnlyList<FileBrowserItem> VisibleItems() => Project(filterKind: true, includeFolders: true).ToArray();

	/// <summary>The file-only projection retained for editors that place files rather than folders.</summary>
	public IReadOnlyList<FileBrowserItem> VisibleFiles() => Project(filterKind: true, includeFolders: false).ToArray();

	public IReadOnlyList<FileBrowserFolder> Folders()
	{
		var result = new List<FileBrowserFolder>
		{
			new("", Scope.ScopeLabel, 0, IsRoot: true)
		};
		foreach (var folder in _directories.OrderBy(path => path, FolderPathComparer.Instance))
			result.Add(new(folder, Label(folder), folder.Count(character => character == '/') + 1, IsRoot: false));
		return result;
	}

	/// <summary>Hierarchical folder order: depth-first, segment by segment, so a
	/// parent always precedes its children and siblings stay together. A plain
	/// string sort would place "a-b" before "a/b" and break the nesting.</summary>
	private sealed class FolderPathComparer : IComparer<string>
	{
		public static readonly FolderPathComparer Instance = new();

		public int Compare(string? x, string? y)
		{
			if (ReferenceEquals(x, y)) return 0;
			if (x is null) return -1;
			if (y is null) return 1;
			var xSegments = x.Split('/');
			var ySegments = y.Split('/');
			var shared = Math.Min(xSegments.Length, ySegments.Length);
			for (var index = 0; index < shared; index++)
			{
				var compared = string.Compare(xSegments[index], ySegments[index], StringComparison.OrdinalIgnoreCase);
				if (compared != 0) return compared;
			}
			return xSegments.Length.CompareTo(ySegments.Length);
		}
	}

	public IReadOnlyList<FileBrowserBreadcrumb> Breadcrumbs()
	{
		var result = new List<FileBrowserBreadcrumb> { new(Scope.ScopeLabel, Folder is null ? null : "") };
		if (Folder is not { Length: > 0 } folder) return result;
		var current = "";
		foreach (var segment in folder.Split('/', StringSplitOptions.RemoveEmptyEntries))
		{
			current = current.Length == 0 ? segment : current + "/" + segment;
			result.Add(new(Label(segment), current));
		}
		return result;
	}

	public IReadOnlyList<FileBrowserCommand> CommandsFor(string? relativePath)
	{
		if (relativePath is null)
			return
			[
				new(FileBrowserCommandIds.NewFolder, "New folder", "folder-plus", Enabled: true, Group: "create"),
				new(FileBrowserCommandIds.Import, "Import", "upload", Enabled: true, Group: "create")
			];
		var item = Item(relativePath);
		if (item is null)
		{
			// Folders supplied through SetDirectories are still real rows the wrapper
			// can act on, so their contextual commands must not disappear.
			var folderPath = Scope.Normalize(relativePath);
			if (folderPath.Length == 0 || !_directories.Contains(folderPath))
				return Array.Empty<FileBrowserCommand>();
			item = new FileBrowserItem(folderPath, Label(folderPath), "folder", "Folder", "folder", IsFolder: true);
		}
		if (item.IsGenerated)
			return
			[
				new(FileBrowserCommandIds.Open, "Open", "open", Enabled: item.CanOpen),
				new(FileBrowserCommandIds.CopyPath, "Copy project path", "copy", Enabled: true, Group: "copy")
			];
		var commands = new List<FileBrowserCommand>();
		if (item.IsFolder)
		{
			commands.Add(new(FileBrowserCommandIds.Open, "Open folder", "folder-open", Enabled: true));
			commands.Add(new(FileBrowserCommandIds.CopyPath, "Copy project path", "copy", Enabled: true, Group: "copy"));
			commands.Add(new(FileBrowserCommandIds.Rename, "Rename…", "edit", Enabled: !item.IsGenerated, Group: "edit"));
			commands.Add(new(FileBrowserCommandIds.Delete, "Delete…", "trash", Enabled: !item.IsGenerated, Destructive: true, Group: "destructive"));
			return commands;
		}
		commands.Add(new(FileBrowserCommandIds.Open, "Open", "open", Enabled: item.CanOpen));
		if (item.KindKey == "scene" && !item.IsMainLevel)
			commands.Add(new(FileBrowserCommandIds.SetMainLevel, "Set as main level", "flag", Enabled: item.CanEdit));
		commands.Add(new(FileBrowserCommandIds.CopyPath, "Copy project path", "copy", Enabled: true, Group: "copy"));
		commands.Add(new(FileBrowserCommandIds.Rename, "Rename…", "edit", Enabled: !item.IsGenerated && item.CanEdit, Group: "edit"));
		commands.Add(new(FileBrowserCommandIds.Delete, "Delete…", "trash", Enabled: !item.IsGenerated && item.CanEdit, Destructive: true, Group: "destructive"));
		return commands;
	}

	public string EmptyMessage()
	{
		if (_items.Count == 0) return "This project has no content yet. Create a scene, script or folder to begin.";
		if (!ShowGenerated && _items.All(item => item.IsGenerated))
			return "Only generated engine files are present. Import or create game content, or reveal generated files.";
		if (!string.IsNullOrWhiteSpace(Query)) return "No content matches “" + Query + "” in this scope.";
		if (KindFilter is not null) return "No content of this type is present in this scope.";
		return "This folder is empty. Add content or choose another folder.";
	}

	private void SetFolder(string? folder, bool recordHistory)
	{
		if (Folder == folder) return;
		Folder = folder;
		_selectedPath = _selectedPath is { } selected
			&& (_items.Any(item => item.RelativePath == selected) || _directories.Contains(selected))
			? selected : null;
		if (recordHistory)
		{
			if (_historyIndex < _history.Count - 1)
				_history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
			if (_history[_historyIndex] != folder)
			{
				_history.Add(folder);
				_historyIndex = _history.Count - 1;
			}
		}
		Changed?.Invoke(this, EventArgs.Empty);
	}

	private void SetSelection(string? path)
	{
		if (string.Equals(_selectedPath, path, StringComparison.Ordinal)) return;
		_selectedPath = path;
		Changed?.Invoke(this, EventArgs.Empty);
	}

	private IEnumerable<FileBrowserItem> Project(bool filterKind, bool includeFolders)
	{
		var folders = new List<FileBrowserItem>();
		if (includeFolders)
		{
			foreach (var directory in _directories)
			{
				if (!MatchesFolder(directory) || !MatchesSearch(directory, Label(directory), "folder")) continue;
				if (filterKind && KindFilter is not null) continue;
				folders.Add(new FileBrowserItem(directory, Label(directory), "folder", "Folder", "folder", IsFolder: true));
			}
		}
		var files = new List<FileBrowserItem>();
		foreach (var item in _items)
		{
			if (item.IsFolder) continue;
			if (!ShowGenerated && item.IsGenerated) continue;
			if (!MatchesFolder(item.RelativePath)) continue;
			if (filterKind && KindFilter is not null && !string.Equals(item.KindKey, KindFilter, StringComparison.OrdinalIgnoreCase)) continue;
			if (!MatchesSearch(item.RelativePath, item.Name, item.KindLabel)) continue;
			files.Add(item);
		}
		var orderedFolders = SortDescending
			? folders.OrderByDescending(item => item.Name, StringComparer.OrdinalIgnoreCase)
			: folders.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase);
		IOrderedEnumerable<FileBrowserItem> orderedFiles = (SortKey, SortDescending) switch
		{
			(FileBrowserSortKey.Kind, true) => files.OrderByDescending(item => item.KindLabel, StringComparer.OrdinalIgnoreCase)
				.ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase),
			(FileBrowserSortKey.Kind, false) => files.OrderBy(item => item.KindLabel, StringComparer.OrdinalIgnoreCase)
				.ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase),
			(FileBrowserSortKey.Size, true) => files.OrderByDescending(item => item.Bytes)
				.ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase),
			(FileBrowserSortKey.Size, false) => files.OrderBy(item => item.Bytes)
				.ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase),
			(FileBrowserSortKey.Modified, true) => files.OrderByDescending(item => item.Modified ?? DateTimeOffset.MinValue)
				.ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase),
			(FileBrowserSortKey.Modified, false) => files.OrderBy(item => item.Modified ?? DateTimeOffset.MinValue)
				.ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase),
			(_, true) => files.OrderByDescending(item => item.Name, StringComparer.OrdinalIgnoreCase),
			_ => files.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
		};
		return orderedFolders.Concat(orderedFiles);
	}

	private bool MatchesFolder(string relativePath)
	{
		if (Folder is null) return true;
		var parent = Parent(relativePath);
		return Folder.Length == 0 ? parent is null : string.Equals(parent, Folder, StringComparison.Ordinal);
	}

	private bool MatchesSearch(string path, string name, string kindLabel)
	{
		if (Query.Length == 0) return true;
		var haystack = Tolerant(name + " " + path + " " + kindLabel);
		return Query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
			.All(term => haystack.Contains(Tolerant(term), StringComparison.OrdinalIgnoreCase));
	}

	private static string Tolerant(string value) => string.Join(' ',
		value.Split([' ', '_', '-', '.', '/'], StringSplitOptions.RemoveEmptyEntries));

	private string? Parent(string path)
	{
		var slash = path.LastIndexOf('/');
		return slash < 0 ? null : path[..slash];
	}

	private static string Label(string path)
	{
		var slash = path.LastIndexOf('/');
		return slash < 0 ? path : path[(slash + 1)..];
	}
}
