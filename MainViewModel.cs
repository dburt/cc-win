using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;

namespace ClaudeSessions;

public sealed class SessionVM : Observable
{
    private readonly SessionTail _tail;
    private bool _visible = true;
    private bool _expanded;
    private bool _treeSelected;
    private SessionState _state;
    private string? _givenTitle;

    public SessionVM(FileFact fact, ProjectVM project)
    {
        Path = fact.Path;
        Project = project;
        ParentId = fact.ParentId;
        SpawnKey = fact.SpawnKey;
        _givenTitle = fact.Title;
        Root = fact.Root;
        Agent = fact.Agent;
        RootLabel = Discovery.DescribeRoot(fact.Root);
        SessionId = fact.SessionId;
        Length = fact.Length;
        LastWriteUtc = fact.LastWriteUtc;
        _tail = new SessionTail(Path, Agent);
    }

    public string Path { get; }
    public string SessionId { get; }
    public string Root { get; }
    public Agent Agent { get; }
    public bool IsCodex => Agent == Agent.Codex;
    public string RootLabel { get; }
    public ProjectVM Project { get; }

    public string? ParentId { get; }
    public string? SpawnKey { get; }
    public bool IsSubagent => ParentId is not null;
    public SessionVM? Parent { get; set; }
    /// <summary>The list this session sits in: its project's, or its parent session's.</summary>
    public ObservableCollection<SessionVM>? Siblings { get; set; }
    public ObservableCollection<SessionVM> Subagents { get; } = new();
    public SessionDigest Digest { get; private set; } = new();

    public long Length { get; private set; }
    public DateTime LastWriteUtc { get; private set; }

    public bool IsVisible { get => _visible; set => Set(ref _visible, value); }

    public bool IsExpanded { get => _expanded; set => Set(ref _expanded, value); }

    /// <summary>Highlighted in the session list.</summary>
    public bool IsSelected { get => _treeSelected; set => Set(ref _treeSelected, value); }

    /// <summary>Opens everything this session is nested in, so the list can show it.</summary>
    public void Reveal()
    {
        Project.IsExpanded = true;
        for (var above = Parent; above is not null; above = above.Parent) above.IsExpanded = true;
    }

    public string Title => string.IsNullOrWhiteSpace(_givenTitle) ? Digest.DisplayTitle : _givenTitle;
    public string ShortId => SessionId.Length >= 8 ? SessionId[..8] : SessionId;
    public string Ago => Format.Ago(LastActivity);
    public string SizeText => Format.Bytes(Length);
    public string TurnsText => $"{Digest.UserTurns} turn{(Digest.UserTurns == 1 ? "" : "s")}";
    public string SubagentsText => Subagents.Count switch { 0 => "", 1 => " · 1 subagent", var n => $" · {n} subagents" };
    public string ModelText => Digest.Model ?? "";
    public string TokensText => Format.Tokens(Digest.Usage.Total);
    public string BranchText => Digest.GitBranch ?? "";
    public string CwdText => Digest.Cwd is { } c ? Discovery.PrettyPath(c) : Project.DisplayPath;

    /// <summary>
    /// When this session or any of its subagents last did something: the newest record's timestamp.
    /// The file's write time only stands in for a transcript without one, because the tools also
    /// write bookkeeping records to sessions where nothing is happening.
    /// </summary>
    public DateTimeOffset LastActivity => Subagents.Select(s => s.LastActivity)
        .Append(Digest.LastSeen ?? new DateTimeOffset(LastWriteUtc, TimeSpan.Zero))
        .Max();

    /// <summary>The most pressing of this session's own state and its subagents'.</summary>
    public SessionState State { get => _state; private set => Set(ref _state, value); }

    /// <summary>
    /// Brings up to date what changes without the file growing. <paramref name="parentOpen"/> is what
    /// the registry says of the session a subagent belongs to, as subagents are not listed in it.
    /// </summary>
    public void Tick(DateTimeOffset now, SessionRegistry registry, SessionState? parentOpen = null)
    {
        var open = IsSubagent ? parentOpen : registry.StateOf(Root, SessionId);
        foreach (var sub in Subagents) sub.Tick(now, registry, open);
        Sorting.Sort(Subagents, ByActivity);

        var recent = now - LastActivity < TimeSpan.FromMinutes(2) ? SessionState.Recent : SessionState.Closed;
        var own = !IsSubagent ? open ?? recent
                : open == SessionState.Closed ? SessionState.Closed : recent;
        State = Subagents.Select(s => s.State).Append(own).Max();
        Raise(nameof(Ago));
    }

    public static readonly Comparison<SessionVM> ByActivity =
        (a, b) => b.LastActivity.CompareTo(a.LastActivity);

    public string Haystack => $"{Title} {SessionId} {CwdText} {BranchText} {ModelText}".ToLowerInvariant();

    /// <summary>Reads any newly appended records into the digest. Safe to call off the UI thread.</summary>
    public bool Pump(FileFact? fact = null)
    {
        if (fact is not null)
        {
            Length = fact.Length;
            LastWriteUtc = fact.LastWriteUtc;
            _givenTitle = fact.Title;
        }

        var before = Digest.Records;
        foreach (var e in _tail.ReadNew()) Digest.Apply(e);
        return Digest.Records > before;
    }

    public void ResetDigest()
    {
        _tail.Rewind();
        Digest = new SessionDigest();
    }

    public void NotifyChanged()
    {
        Raise(nameof(Title)); Raise(nameof(SizeText));
        Raise(nameof(TurnsText)); Raise(nameof(ModelText)); Raise(nameof(TokensText));
        Raise(nameof(BranchText)); Raise(nameof(CwdText));
        Raise(nameof(LastActivity)); Raise(nameof(Digest)); Raise(nameof(SubagentsText));
    }
}

public sealed class ProjectVM : Observable
{
    private bool _visible = true;
    private bool _expanded = true;
    private bool _treeSelected;

    public ProjectVM(string dir, string root)
    {
        Dir = dir;
        Root = root;
        RootLabel = Discovery.DescribeRoot(root);
        FolderName = System.IO.Path.GetFileName(dir);
        DisplayPath = Discovery.PrettyPath(Discovery.DecodeProjectFolder(FolderName));
    }

    public string Dir { get; }
    public string Root { get; }
    public string RootLabel { get; }
    public string FolderName { get; }
    public string DisplayPath { get; private set; }

    public ObservableCollection<SessionVM> Sessions { get; } = new();

    public bool IsVisible { get => _visible; set => Set(ref _visible, value); }
    public bool IsExpanded { get => _expanded; set => Set(ref _expanded, value); }
    public bool IsSelected { get => _treeSelected; set => Set(ref _treeSelected, value); }

    public string Name => System.IO.Path.GetFileName(DisplayPath.TrimEnd('/', '\\')) is { Length: > 0 } n ? n : DisplayPath;
    public string CountText => $"{Sessions.Count(s => s.IsVisible)}";
    public SessionState State => Sessions.Where(s => s.IsVisible).Select(s => s.State).DefaultIfEmpty().Max();
    public DateTimeOffset Newest => Sessions.Count == 0 ? DateTimeOffset.MinValue : Sessions.Max(s => s.LastActivity);

    /// <summary>
    /// Prefer a cwd recorded inside the transcripts over the lossy folder-name encoding — but one
    /// that encodes to this folder, because a session's cwd moves whenever it changes directory.
    /// </summary>
    public void AdoptRealPath()
    {
        var cwd = Sessions.Select(s => s.Digest.StartCwd)
                          .FirstOrDefault(c => c is not null && Discovery.EncodeProjectFolder(c) == FolderName);
        if (cwd is null) return;
        var pretty = Discovery.PrettyPath(cwd);
        if (pretty == DisplayPath) return;
        DisplayPath = pretty;
        Raise(nameof(DisplayPath));
        Raise(nameof(Name));
    }

    public void NotifyChanged()
    {
        Raise(nameof(CountText));
        Raise(nameof(State));
    }
}

/// <summary>One of the buttons above the search results: a group of matches and how many it holds.</summary>
public sealed class ResultGroupVM(ResultGroup group, Action onSelected) : Observable
{
    private int _count;
    private bool _selected = group == ResultGroup.All;

    public ResultGroup Group => group;
    public string Label => group.ToString();
    public string Text => $"{Label} {Count:N0}";
    public int Count { get => _count; set { if (Set(ref _count, value)) Raise(nameof(Text)); } }
    public bool IsSelected { get => _selected; set { if (Set(ref _selected, value) && value) onSelected(); } }
}

public sealed class MainViewModel : Observable
{
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<string, ProjectVM> _projects = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SessionVM> _sessions = new(StringComparer.OrdinalIgnoreCase);

    private SessionTail? _transcriptTail;
    private TimelineBuilder _builder = new();
    private bool _polling;

    private readonly SearchEngine _search = new();
    private readonly DispatcherTimer _searchDebounce;
    private CancellationTokenSource? _searchCancel;
    private HashSet<string> _contentMatches = new(StringComparer.OrdinalIgnoreCase);
    private bool _searching;
    private string _searchSummary = "";
    private Task _load = Task.CompletedTask;

    private SessionVM? _selected;
    private string _sessionFilter = "";
    private string _transcriptFilter = "";
    private bool _showThinking = true, _showTools = true, _showNotices, _follow = true;
    private bool _showClaude = true, _showCodex = true, _openOnly;
    private string _status = "Starting up…";
    private bool _autoSelected;

    public MainViewModel()
    {
        Timeline = new ObservableCollection<TimelineItem>();
        TimelineView = BuildView(Timeline);

        RefreshCommand = new RelayCommand(() => _ = PollAsync(force: true));
        RevealCommand = new RelayCommand(Reveal, _ => Selected is not null);
        CopyTextCommand = new RelayCommand(
            p => { try { Clipboard.SetText((string)p!); } catch { } },
            p => p is string { Length: > 0 });
        ExportCommand = new RelayCommand(_ => _ = ExportAsync(), _ => Selected is not null);
        ResumeCommand = new RelayCommand(Resume, _ => Selected is { IsSubagent: false });
        ExpandAllToolsCommand = new RelayCommand(() => SetToolExpansion(true));
        CollapseAllToolsCommand = new RelayCommand(() => SetToolExpansion(false));

        UsageCommand = new RelayCommand(_ => UsageRequested?.Invoke(this, EventArgs.Empty), _ => _autoSelected);
        OpenSessionCommand = new RelayCommand(p => { if (p is SessionVM session) Selected = session; });
        JumpCommand = new RelayCommand(p => { if (p is SearchHit hit) _ = JumpAsync(hit); });
        ClearSearchCommand = new RelayCommand(() => SessionFilter = "");
        CycleThemeCommand = new RelayCommand(() => Theme = Theme switch
        {
            ThemePreference.System => ThemePreference.Light,
            ThemePreference.Light => ThemePreference.Dark,
            _ => ThemePreference.System,
        });

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => _ = PollAsync();

        // Typing filters the session list instantly; scanning transcript bodies waits for a pause.
        _searchDebounce = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(280) };
        _searchDebounce.Tick += (_, _) => { _searchDebounce.Stop(); _ = RunContentSearchAsync(); };

        ResultGroups = Enum.GetValues<ResultGroup>().Select(g => new ResultGroupVM(g, () => SelectResultGroup(g))).ToList();
    }

    public ObservableCollection<ProjectVM> Projects { get; } = new();
    public ObservableCollection<TimelineItem> Timeline { get; private set; }
    public ICollectionView TimelineView { get; private set; }

    public ICommand RefreshCommand { get; }
    public ICommand RevealCommand { get; }
    /// <summary>Copies its parameter to the clipboard; used by the detail panel's copy icons.</summary>
    public ICommand CopyTextCommand { get; }
    public ICommand ExportCommand { get; }
    public ICommand ResumeCommand { get; }
    public ICommand ExpandAllToolsCommand { get; }
    public ICommand CollapseAllToolsCommand { get; }
    public ICommand JumpCommand { get; }
    public ICommand OpenSessionCommand { get; }
    /// <summary>Available once every session has been read, so that the totals are complete.</summary>
    public ICommand UsageCommand { get; }
    public ICommand ClearSearchCommand { get; }
    public ICommand CycleThemeCommand { get; }

    public event EventHandler? ScrollToEndRequested;
    public event EventHandler<int>? ScrollToItemRequested;
    public event EventHandler? UsageRequested;
    /// <summary>Handled by a modal dialog, so the outcome is known once it returns.</summary>
    public event EventHandler<ExportViewModel>? ExportRequested;

    /// <summary>Optional "--session &lt;text&gt;" filter used to pick the session opened at startup.</summary>
    public string? StartupSessionQuery { get; set; }

    /// <summary>Extra "--root &lt;dir&gt;" folders to scan, e.g. an archived or copied history tree.</summary>
    public List<string> ExtraRoots { get; } = new();

    public string Status { get => _status; private set => Set(ref _status, value); }

    public SessionVM? Selected
    {
        get => _selected;
        set
        {
            var previous = _selected;
            if (!Set(ref _selected, value)) return;
            if (previous is not null) previous.IsSelected = false;
            if (value is not null)
            {
                value.Reveal();
                value.IsSelected = true;
            }
            Raise(nameof(HasSelection));
            Raise(nameof(SelectedDetail));
            _load = LoadTranscriptAsync();
        }
    }

    public bool HasSelection => Selected is not null;
    public SessionDetail? SelectedDetail => Selected is { } s ? new SessionDetail(s) : null;

    public string SessionFilter
    {
        get => _sessionFilter;
        set
        {
            if (!Set(ref _sessionFilter, value)) return;
            ApplySessionFilter();
            Raise(nameof(HighlightTerm));
            QueueContentSearch();
        }
    }

    public string TranscriptFilter
    {
        get => _transcriptFilter;
        set
        {
            if (!Set(ref _transcriptFilter, value)) return;
            TimelineView.Refresh();
            Raise(nameof(VisibleCountText));
            Raise(nameof(HighlightTerm));
        }
    }

    /// <summary>
    /// What the transcript paints as a match. The in-transcript filter wins; otherwise a
    /// content search term is highlighted too, so a jumped-to hit is visible on arrival.
    /// </summary>
    public string HighlightTerm =>
        !string.IsNullOrWhiteSpace(TranscriptFilter) ? TranscriptFilter
        : SessionFilter.Trim().Length >= SearchEngine.MinQueryLength ? SessionFilter
        : "";

    public ObservableCollection<SearchHit> SearchResults { get; } = new();

    public List<ResultGroupVM> ResultGroups { get; }
    private ResultGroup _resultGroup;

    private void SelectResultGroup(ResultGroup group)
    {
        _resultGroup = group;
        foreach (var g in ResultGroups) g.IsSelected = g.Group == group;
        QueueContentSearch();
    }

    /// <summary>True even when the chosen group is empty, so there is still a way to pick another.</summary>
    public bool HasSearched => SearchSummary.Length > 0;
    public bool IsSearching { get => _searching; private set => Set(ref _searching, value); }
    public string SearchSummary { get => _searchSummary; private set { if (Set(ref _searchSummary, value)) Raise(nameof(HasSearched)); } }

    public bool ShowThinking { get => _showThinking; set { if (Set(ref _showThinking, value)) RefreshTimelineView(); } }
    public bool ShowTools { get => _showTools; set { if (Set(ref _showTools, value)) RefreshTimelineView(); } }
    public bool ShowNotices { get => _showNotices; set { if (Set(ref _showNotices, value)) RefreshTimelineView(); } }
    public bool ShowClaude { get => _showClaude; set { if (Set(ref _showClaude, value)) OnSessionPillChanged(); } }
    public bool ShowCodex { get => _showCodex; set { if (Set(ref _showCodex, value)) OnSessionPillChanged(); } }
    public bool OpenOnly
    {
        get => _openOnly;
        set
        {
            if (!Set(ref _openOnly, value)) return;
            OnSessionPillChanged();
            // Once, not on every poll, so the user can still collapse them.
            if (value)
                foreach (var s in _sessions.Values.Where(s => s.IsVisible))
                    if (s.Subagents.Any(sub => sub.IsVisible)) s.IsExpanded = true;
        }
    }
    public bool Follow { get => _follow; set { if (Set(ref _follow, value) && value) ScrollToEndRequested?.Invoke(this, EventArgs.Empty); } }

    public ThemePreference Theme
    {
        get => AppSettings.Current.Theme;
        set
        {
            if (AppSettings.Current.Theme == value) return;
            AppSettings.Current.Theme = value;
            AppSettings.Current.Save();
            ThemeManager.Apply(value);
            Raise(nameof(Theme));
            Raise(nameof(ThemeLabel));
        }
    }

    public string ThemeLabel => Theme switch
    {
        ThemePreference.Light => "Light",
        ThemePreference.Dark => "Dark",
        _ => "Auto",
    };

    public string VisibleCountText
    {
        get
        {
            var shown = TimelineView.Cast<object>().Count();
            return shown == Timeline.Count ? $"{shown} items" : $"{shown} of {Timeline.Count} items";
        }
    }

    public void Start()
    {
        _ = PollAsync(force: true);
        _timer.Start();
    }

    public void Stop() => _timer.Stop();

    // ---------- discovery + polling ----------

    private async Task PollAsync(bool force = false)
    {
        if (_polling) return;
        _polling = true;
        try
        {
            var roots = ExtraRoots.ToList();
            var (facts, registry) = await Task.Run(() =>
            {
                var found = Scanner.Scan(roots);
                var claude = found.Where(f => f.Agent == Agent.Claude).Select(f => f.Root).Distinct();
                return (found, SessionRegistry.Read(claude));
            });

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pending = new List<(SessionVM Session, FileFact Fact)>();
            var addedProject = false;
            var rosterChanged = false;

            foreach (var fact in facts)
            {
                seen.Add(fact.Path);

                if (!_projects.TryGetValue(fact.ProjectDir, out var project))
                {
                    project = new ProjectVM(fact.ProjectDir, fact.Root);
                    _projects[fact.ProjectDir] = project;
                    Projects.Add(project);
                    addedProject = true;
                }

                if (!_sessions.TryGetValue(fact.Path, out var session))
                {
                    session = new SessionVM(fact, project);
                    _sessions[fact.Path] = session;
                    pending.Add((session, fact));
                    rosterChanged = true;
                }
                else if (force || fact.Length != session.Length || fact.LastWriteUtc != session.LastWriteUtc)
                {
                    pending.Add((session, fact));
                }
            }

            foreach (var gone in _sessions.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                var session = _sessions[gone];
                session.Siblings?.Remove(session);
                _sessions.Remove(gone);
                _search.Forget(gone);
                rosterChanged = true;
                if (ReferenceEquals(Selected, session)) Selected = null;
            }

            if (rosterChanged)
            {
                PlaceSessions();
                LinkSubagents(Timeline);
                Raise(nameof(SelectedDetail));
            }

            if (pending.Count > 0)
                await Task.Run(() => Parallel.ForEach(pending, new ParallelOptions { MaxDegreeOfParallelism = 8 },
                                                      p => p.Session.Pump(p.Fact)));

            foreach (var (session, _) in pending)
            {
                session.NotifyChanged();
                session.Project.AdoptRealPath();
            }

            // One clock reading, so that dots, labels, order and the Open filter all agree.
            var now = DateTimeOffset.Now;
            foreach (var project in Projects)
            {
                foreach (var session in project.Sessions) session.Tick(now, registry);
                Sorting.Sort(project.Sessions, SessionVM.ByActivity);
            }
            if (addedProject || pending.Count > 0) Sorting.Sort(Projects, ProjectOrder);

            ApplySessionFilter();
            UpdateStatus(facts.Count(f => f.ParentId is null));

            // Sessions appearing or disappearing changes what a live query should match. Growth
            // alone deliberately does not re-run it, so results stay still while you click them.
            if (rosterChanged && SessionFilter.Trim().Length >= SearchEngine.MinQueryLength)
                QueueContentSearch();

            if (!_autoSelected && Projects.Count > 0)
            {
                _autoSelected = true;
                var newest = _sessions.Values.OrderBy(s => s.IsSubagent).ThenByDescending(s => s.LastActivity);
                Selected = StartupSessionQuery is { Length: > 0 } q
                    ? newest.FirstOrDefault(s => s.Haystack.Contains(q.ToLowerInvariant())) ?? newest.First()
                    : newest.FirstOrDefault();
            }

            await AppendLiveTranscriptAsync();
        }
        catch (Exception ex)
        {
            Status = "Scan failed: " + ex.Message;
        }
        finally
        {
            _polling = false;
        }
    }

    /// <summary>
    /// Puts each session in its project's list, or a subagent under the session that started it.
    /// One whose parent is gone is listed on its own rather than lost.
    /// </summary>
    private void PlaceSessions()
    {
        var byId = _sessions.Values.ToLookup(s => (s.Root, s.SessionId));
        foreach (var session in _sessions.Values)
        {
            session.Parent = session.ParentId is { } id
                ? byId[(session.Root, id)].FirstOrDefault(p => p != session) : null;
            var home = session.Parent?.Subagents ?? session.Project.Sessions;
            if (ReferenceEquals(session.Siblings, home)) continue;
            session.Siblings?.Remove(session);
            home.Add(session);
            session.Siblings = home;
        }
    }

    private static readonly Comparison<ProjectVM> ProjectOrder =
        (a, b) => b.Newest.CompareTo(a.Newest);

    private void UpdateStatus(int fileCount)
    {
        var open = _sessions.Values.Count(s => !s.IsSubagent && s.State != SessionState.Closed);
        var roots = Projects.Select(p => p.RootLabel).Distinct().Count();
        Status = fileCount == 0
            ? "No transcripts found. Checked ~/.claude/projects and ~/.codex/sessions on Windows and in every WSL distro."
            : $"{fileCount} sessions across {Projects.Count} projects, {roots} location{(roots == 1 ? "" : "s")}"
              + (open > 0 ? $" · {open} open" : "");
    }

    // ---------- content search ----------

    private const int MaxHits = 300;

    private void QueueContentSearch()
    {
        _searchCancel?.Cancel();
        _searchDebounce.Stop();

        if (SessionFilter.Trim().Length < SearchEngine.MinQueryLength)
        {
            SearchResults.Clear();
            SearchSummary = "";
            IsSearching = false;
            if (_contentMatches.Count > 0)
            {
                _contentMatches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                ApplySessionFilter();
            }
            return;
        }

        IsSearching = true;
        _searchDebounce.Start();
    }

    private async Task RunContentSearchAsync()
    {
        var query = SessionFilter.Trim();
        if (query.Length < SearchEngine.MinQueryLength) { IsSearching = false; return; }

        _searchCancel?.Cancel();
        var cancel = _searchCancel = new CancellationTokenSource();
        var token = cancel.Token;

        var group = _resultGroup;

        // Newest first, so the most relevant sessions fill the result cap.
        var targets = _sessions.Values.Where(IsShown).OrderByDescending(s => s.LastActivity).ToList();

        SearchOutcome outcome;
        try
        {
            outcome = await Task.Run(() => _search.Search(query, targets, MaxHits, token, group), token);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            IsSearching = false;
            SearchSummary = "Search failed: " + ex.Message;
            return;
        }

        if (token.IsCancellationRequested || !string.Equals(query, SessionFilter.Trim(), StringComparison.Ordinal))
            return;

        SearchResults.Clear();
        foreach (var hit in outcome.Hits) SearchResults.Add(hit);
        foreach (var g in ResultGroups) g.Count = outcome.Counts[(int)g.Group];

        _contentMatches = outcome.MatchedPaths;
        ApplySessionFilter();

        IsSearching = false;
        SearchSummary = outcome.TotalMatches == 0
            ? "No messages match"
            : outcome.Truncated
                ? $"Showing first {outcome.Hits.Count} of {outcome.TotalMatches:N0} matches in {outcome.SessionsMatched} sessions"
                : $"{outcome.TotalMatches:N0} match{(outcome.TotalMatches == 1 ? "" : "es")} in {outcome.SessionsMatched} session{(outcome.SessionsMatched == 1 ? "" : "s")}";
    }

    private async Task JumpAsync(SearchHit hit)
    {
        if (!ReferenceEquals(Selected, hit.Session)) Selected = hit.Session;
        await _load;

        // A hit is useless if its category is switched off or filtered away.
        switch (hit.Kind)
        {
            case ItemKind.Thinking: ShowThinking = true; break;
            case ItemKind.Tool: ShowTools = true; break;
            case ItemKind.Notice: ShowNotices = true; break;
        }
        if (!string.IsNullOrEmpty(TranscriptFilter)) TranscriptFilter = "";

        // The match is inside the row, so a closed one would hide what was searched for.
        if (hit.Ordinal < Timeline.Count)
        {
            if (Timeline[hit.Ordinal] is ToolItem tool) tool.IsExpanded = true;
            if (Timeline[hit.Ordinal] is ThinkingItem thinking) thinking.IsExpanded = true;
        }

        Follow = false;
        ScrollToItemRequested?.Invoke(this, hit.Ordinal);
    }

    // ---------- transcript ----------

    private async Task LoadTranscriptAsync()
    {
        var session = Selected;
        _builder = new TimelineBuilder(session?.Agent ?? Agent.Claude);
        _transcriptTail = null;

        if (session is null)
        {
            SwapTimeline(new ObservableCollection<TimelineItem>());
            return;
        }

        var tail = new SessionTail(session.Path, session.Agent);
        var entries = await Task.Run(() => tail.ReadNew().ToList());

        // A different session may have been picked while we were reading.
        if (!ReferenceEquals(session, Selected)) return;

        _transcriptTail = tail;
        var items = new ObservableCollection<TimelineItem>();
        foreach (var entry in entries)
            foreach (var item in _builder.Consume(entry))
                items.Add(item);

        LinkSubagents(items);
        SwapTimeline(items);
        if (Follow) ScrollToEndRequested?.Invoke(this, EventArgs.Empty);
    }

    private async Task AppendLiveTranscriptAsync()
    {
        if (_transcriptTail is null || Selected is null) return;

        var tail = _transcriptTail;
        var entries = await Task.Run(() => tail.ReadNew().ToList());
        if (entries.Count == 0 || !ReferenceEquals(tail, _transcriptTail)) return;

        var added = 0;
        foreach (var entry in entries)
            foreach (var item in _builder.Consume(entry))
            {
                Timeline.Add(item);
                added++;
            }

        if (added == 0) return;
        LinkSubagents(Timeline);
        Raise(nameof(VisibleCountText));
        if (Follow) ScrollToEndRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Connects each call that started a subagent to that subagent's own transcript.</summary>
    private void LinkSubagents(IEnumerable<TimelineItem> items)
    {
        if (Selected is not { Subagents.Count: > 0 } session) return;
        var started = session.Subagents.Where(s => s.SpawnKey is not null).ToLookup(s => s.SpawnKey);
        foreach (var tool in items.OfType<ToolItem>())
            if (tool.SpawnKey is not null) tool.Subagent = started[tool.SpawnKey].FirstOrDefault();
    }

    private void SwapTimeline(ObservableCollection<TimelineItem> items)
    {
        Timeline = items;
        TimelineView = BuildView(items);
        Raise(nameof(Timeline));
        Raise(nameof(TimelineView));
        Raise(nameof(VisibleCountText));
    }

    private ICollectionView BuildView(ObservableCollection<TimelineItem> items)
    {
        var view = new CollectionViewSource { Source = items }.View;
        view.Filter = o => o is TimelineItem item && PassesFilter(item);
        return view;
    }

    private bool PassesFilter(TimelineItem item)
    {
        switch (item.Kind)
        {
            case ItemKind.Thinking when !ShowThinking: return false;
            case ItemKind.Tool when !ShowTools: return false;
            // A date divider only means something in an unfiltered, chronological view.
            case ItemKind.Day: return string.IsNullOrWhiteSpace(TranscriptFilter);
            // API errors stay visible regardless — they are part of what happened, not noise.
            case ItemKind.Notice when !ShowNotices && item is not NoticeItem { IsError: true }: return false;
        }

        var needle = TranscriptFilter;
        return string.IsNullOrWhiteSpace(needle)
            || item.Search.Contains(needle.Trim().ToLowerInvariant(), StringComparison.Ordinal);
    }

    private void RefreshTimelineView()
    {
        TimelineView.Refresh();
        Raise(nameof(VisibleCountText));
    }

    private void SetToolExpansion(bool expanded)
    {
        foreach (var item in Timeline)
        {
            if (item is ToolItem t) t.IsExpanded = expanded;
            else if (item is ThinkingItem k) k.IsExpanded = expanded;
        }
    }

    /// <summary>Whether the pills above the session list let this session through.</summary>
    private bool IsShown(SessionVM session) =>
        (session.IsCodex ? ShowCodex : ShowClaude) && (!OpenOnly || session.State != SessionState.Closed);

    private void OnSessionPillChanged()
    {
        ApplySessionFilter();
        QueueContentSearch();
    }

    private void ApplySessionFilter()
    {
        var needle = SessionFilter.Trim().ToLowerInvariant();

        foreach (var project in Projects)
        {
            var any = false;
            foreach (var session in project.Sessions) any |= ApplyFilter(session, needle);
            project.IsVisible = any;
            if (needle.Length > 0 && any) project.IsExpanded = true;
            project.NotifyChanged();
        }
    }

    private bool ApplyFilter(SessionVM session, string needle)
    {
        var inSubagent = false;
        foreach (var sub in session.Subagents) inSubagent |= ApplyFilter(sub, needle);
        if (needle.Length > 0 && inSubagent) session.IsExpanded = true;

        // Metadata match or a message inside it matched — otherwise searching for a
        // phrase you only ever said mid-conversation empties the whole session list.
        // A session the pills hide still lists if one of its subagents does, to hold it.
        return session.IsVisible = inSubagent
                                   || IsShown(session)
                                   && (needle.Length == 0
                                       || session.Haystack.Contains(needle, StringComparison.Ordinal)
                                       || _contentMatches.Contains(session.Path));
    }

    // ---------- commands ----------

    /// <summary>Totals over the last so many days counting today, or over all time.</summary>
    public UsageReport BuildUsage(int? days)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        return new UsageReport(
            _sessions.Values.Select(s => new SessionSpend(s.Project.DisplayPath, s.Agent, s.IsSubagent, s.Digest.Spends())),
            days is { } n ? today.AddDays(1 - n) : null, today);
    }

    private void Reveal(object? _)
    {
        if (Selected is not { } s) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{s.Path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Status = "Could not open Explorer: " + ex.Message;
        }
    }

    /// <summary>
    /// Opens a terminal running `claude --resume &lt;id&gt;` or `codex resume &lt;id&gt;` in the session's own working directory,
    /// inside the WSL distro the transcript came from when it came from one. The shell is a login
    /// shell because both usually live in a PATH entry only a profile sets up, and it drops
    /// to an interactive shell afterwards so the window survives the agent exiting.
    /// </summary>
    private void Resume(object? _)
    {
        if (Selected is not { } s) return;

        // The id was read off disk and is about to be interpolated into a shell command.
        if (!Regex.IsMatch(s.SessionId, @"^[A-Za-z0-9._-]+$"))
        {
            Status = "That session's id isn't safe to pass to a shell.";
            return;
        }

        // Where it started, not where it last changed directory to: resume looks sessions up by project.
        var cwd = s.Digest.StartCwd;
        var psi = new ProcessStartInfo { UseShellExecute = true };

        if (Discovery.DistroOf(s.Path) is { } distro)
        {
            psi.FileName = "wsl.exe";
            psi.ArgumentList.Add("-d");
            psi.ArgumentList.Add(distro);
            if (!string.IsNullOrEmpty(cwd))
            {
                psi.ArgumentList.Add("--cd");
                psi.ArgumentList.Add(cwd);
            }
            psi.ArgumentList.Add("--");
            psi.ArgumentList.Add("bash");
            psi.ArgumentList.Add("-lic");
            psi.ArgumentList.Add($"{s.Agent.ResumeCommand()} {s.SessionId}; exec bash -i");
        }
        else
        {
            psi.FileName = "powershell.exe";
            if (!string.IsNullOrEmpty(cwd) && Directory.Exists(cwd)) psi.WorkingDirectory = cwd;
            psi.ArgumentList.Add("-NoExit");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add($"{s.Agent.ResumeCommand()} {s.SessionId}");
        }

        try
        {
            Process.Start(psi);
            Status = $"Resuming {s.ShortId} in a new terminal…";
        }
        catch (Exception ex)
        {
            Status = "Could not open a terminal: " + ex.Message;
        }
    }

    private async Task ExportAsync()
    {
        var session = Selected;
        await _load;
        if (session is null || !ReferenceEquals(session, Selected)) return;

        var export = new ExportViewModel(session, Timeline.ToList());
        ExportRequested?.Invoke(this, export);
        if (export.Outcome is { } outcome) Status = outcome;
    }
}

/// <summary>Flat, bindable snapshot of the selected session for the details pane.</summary>
public sealed class SessionDetail
{
    public SessionDetail(SessionVM s)
    {
        var d = s.Digest;
        Title = s.Title;
        SessionId = s.SessionId;
        Path = s.Path;
        Location = s.RootLabel;
        Parent = s.Parent;
        VersionLabel = $"{s.Agent.Product()} version";
        Cwd = s.CwdText;
        Branch = string.IsNullOrEmpty(d.GitBranch) ? "—" : d.GitBranch!;
        Model = string.IsNullOrEmpty(d.Model) ? "—" : d.Model!;
        Effort = string.IsNullOrEmpty(d.Effort) ? "—" : d.Effort!;
        Version = string.IsNullOrEmpty(d.Version) ? "—" : "v" + d.Version;
        Started = d.FirstSeen?.ToLocalTime().ToString("ddd d MMM yyyy, HH:mm") ?? "—";
        Ended = d.LastSeen?.ToLocalTime().ToString("ddd d MMM yyyy, HH:mm") ?? "—";
        Elapsed = Format.Duration(d.FirstSeen, d.LastSeen);
        Turns = $"{d.UserTurns} user · {d.AssistantTurns} assistant";
        ToolCalls = d.ToolCalls.ToString("N0");
        Records = d.Records.ToString("N0");
        Size = Format.Bytes(s.Length);
        Errors = d.Errors == 0 ? "none" : d.Errors.ToString();
        Tools = d.Tools.Count == 0 ? "—" : string.Join(", ", d.Tools.OrderBy(t => t));

        var costs = Descendants(s).Select(x => x.Digest.CostUsd).ToList();
        Subagents = costs.Count == 0 ? ""
            : costs.Contains(null) ? $"{costs.Count}"
            : $"{costs.Count} · {Format.AudCost(costs.Sum() ?? 0)} on top of the estimate below";

        InputTokens = Format.Tokens(d.Usage.Input);
        OutputTokens = Format.Tokens(d.Usage.Output);
        CacheWrite = Format.Tokens(d.Usage.CacheCreate);
        CacheRead = Format.Tokens(d.Usage.CacheRead);
        TotalTokens = Format.Tokens(d.Usage.Total);
        Cost = d.CostUsd is { } cost ? Format.AudCost(cost) : "—";
    }

    private static IEnumerable<SessionVM> Descendants(SessionVM s)
        => s.Subagents.SelectMany(x => Descendants(x).Prepend(x));

    public string Title { get; }
    public string SessionId { get; }
    public SessionVM? Parent { get; }
    public bool HasParent => Parent is not null;
    public string Path { get; }
    public string Location { get; }
    public string Cwd { get; }
    public string Branch { get; }
    public string Model { get; }
    public string Effort { get; }
    public string Version { get; }
    public string VersionLabel { get; }
    public string Started { get; }
    public string Ended { get; }
    public string Elapsed { get; }
    public string Turns { get; }
    public string ToolCalls { get; }
    public string Records { get; }
    public string Size { get; }
    public string Errors { get; }
    public string Tools { get; }
    public string InputTokens { get; }
    public string OutputTokens { get; }
    public string CacheWrite { get; }
    public string CacheRead { get; }
    public string TotalTokens { get; }
    public string Cost { get; }
    public string Subagents { get; }
}

/// <summary>In-place sort that reorders by Move, so bound selection survives a re-sort.</summary>
public static class Sorting
{
    public static void Sort<T>(ObservableCollection<T> list, Comparison<T> compare)
    {
        for (var i = 1; i < list.Count; i++)
        {
            var item = list[i];
            var j = i - 1;
            while (j >= 0 && compare(list[j], item) > 0) j--;
            if (j + 1 != i) list.Move(i, j + 1);
        }
    }
}
