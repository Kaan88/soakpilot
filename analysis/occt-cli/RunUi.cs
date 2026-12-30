using Windows.Win32.UI.Accessibility;

// The run loop's window side: what RunWatcher sees of OCCT (IRunUi) and the lookups of the
// start phase. Every call into OCCT's UI thread goes through Uia.Call (bounded) and every Find
// is scoped: the status panel is fetched in one cached round trip, the edition and licence
// dialogs are found by their window titles (the window manager's captions, which never wait
// for OCCT), and only a found dialog's own small tree is searched for its Start button.
internal sealed class UiSession : IRunUi
{
    static readonly Lazy<IUIAutomationCacheRequest> NamesCache = new(() => Uia.Cache(new[] { UIA_PROPERTY_ID.UIA_NamePropertyId }, null, full: false));
    static readonly Lazy<IUIAutomationCacheRequest> ButtonsCache = new(() => Uia.Cache(new[] { UIA_PROPERTY_ID.UIA_NamePropertyId, UIA_PROPERTY_ID.UIA_ControlTypePropertyId, UIA_PROPERTY_ID.UIA_IsEnabledPropertyId, UIA_PROPERTY_ID.UIA_IsOffscreenPropertyId, UIA_PROPERTY_ID.UIA_BoundingRectanglePropertyId }, new[] { UIA_PATTERN_ID.UIA_InvokePatternId }, full: true));

    internal Uia.Element Win;
    public UiSession(Uia.Element win) { Win = win; }

    public bool Busy => Uia.Busy;

    // The status panel: the whole tree in one FindAll with the names cached, as before (one
    // round trip per element, which this provider answers reliably; a one-call subtree cache -
    // BuildUpdatedCache - came back with E_FAIL or no answer on this provider and was dropped).
    // The read never holds up the run loop: one is always in flight, the loop picks up its
    // result when it has arrived, and stop / timeout / process-exit checks run every second.
    Task<List<string>>? _read;
    DateTime _readStarted;
    internal const int ReadAbandonMs = 30000;   // a read that takes longer is given up on (its calls still end on their own)

    // null = a read is in progress (nothing new, nothing lost); throws UiaFailure when the last
    // read failed or was abandoned; otherwise the texts of the read that just completed.
    public List<string>? ReadPanel()
    {
        if (_read is not null)
        {
            if (!_read.IsCompleted)
            {
                if ((DateTime.UtcNow - _readStarted).TotalMilliseconds < ReadAbandonMs) return null;
                _read = null;   // abandoned: it counts as in flight until the provider answers
                throw new UiaFailure($"reading the status panel: no answer within {ReadAbandonMs / 1000} s", 0, true);
            }
            var t = _read; _read = null;
            if (t.IsFaulted) throw t.Exception?.InnerException ?? new UiaFailure("reading the status panel failed", 0, false);
            var texts = t.Result;
            StartRead();
            return texts;
        }
        StartRead();
        return null;
    }

    void StartRead()
    {
        if (Uia.Busy) return;
        _readStarted = DateTime.UtcNow;
        // two attempts per cycle: a whole-tree walk fails with E_FAIL now and then while OCCT
        // rebuilds parts of its tree (the previous client swallowed these and returned nothing)
        _read = Uia.Start(() =>
        {
            for (int attempt = 1; ; attempt++)
            {
                try { return Win.FindAll(TreeScope.TreeScope_Descendants, Uia.True(), NamesCache.Value).Select(e => e.Name).ToList(); }
                catch (Exception) when (attempt < 2) { Thread.Sleep(300); }
            }
        }, "reading the status panel");
    }

    public bool NagDialogVisible => DialogStarting("Enjoying OCCT") != 0;

    // OCCT's licence agreement appears when it did not take the config; it is never accepted here
    public bool LicenceDialogVisible => Uia.VisibleWindows().Any(w => System.Text.RegularExpressions.Regex.IsMatch(w.title, "licen[cs]e agreement|end-user licen|\\bEULA\\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase));

    static IntPtr DialogStarting(string prefix) => Uia.VisibleWindows().Where(w => w.title.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Select(w => w.handle).FirstOrDefault();

    // null = no dialog; otherwise what happened. The dialog is its own top-level window; failing
    // that, an in-tree button named exactly "Start" is pressed only when the dialog's text is on
    // screen (the main window's button is "START", so the case-sensitive match tells them apart).
    public string? PressNagStart(bool dialogTextSeen)
    {
        var h = DialogStarting("Enjoying OCCT");
        if (h != 0)
        {
            var r = Uia.Call(() => PressStartIn(Uia.Element.FromHandle(h)), "the edition dialog's Start button");
            if (r is not null) return r;
        }
        if (!dialogTextSeen) return null;
        return Uia.Call(() => PressStartIn(Win, exactCase: true), "the in-tree Start button");
    }

    internal static string? PressStartIn(Uia.Element root, bool exactCase = false)
    {
        var btns = root.FindAll(TreeScope.TreeScope_Descendants, Uia.And(Uia.ControlTypeIs(UIA_CONTROLTYPE_ID.UIA_ButtonControlTypeId), Uia.NameIs("Start", !exactCase)), ButtonsCache.Value);
        foreach (var b in btns)
        {
            string name = b.Name;
            if (!b.IsEnabled) return $"shown, waiting (button '{name}' not enabled yet)";
            var ip = b.Pattern<IUIAutomationInvokePattern>(UIA_PATTERN_ID.UIA_InvokePatternId);
            if (ip is not null) { ip.Invoke(); return $"pressed '{name}'"; }
            return $"shown, but '{name}' has no Invoke pattern";
        }
        return null;
    }

    // ---- start phase (bounded calls, retried by the caller) -----------------------------

    internal const int NavTabItems = 6;   // the left rail: Stability Test, Certificate, Benchmark, ...

    // the control tree is only usable once the main view is built: at least 6 navigation TabItems
    internal int CountNavTabs() => Uia.Call(() => Win.FindAll(TreeScope.TreeScope_Descendants, Uia.ControlTypeIs(UIA_CONTROLTYPE_ID.UIA_TabItemControlTypeId), TabsCache.Value).Count, "counting the navigation tabs");

    // The left navigation rail is a column of TabItems; the first one is "Stability Test".
    internal bool SelectStabilityTab()
    {
        var wr = Win.Bounds;
        var tabs = Uia.Call(() => Win.FindAll(TreeScope.TreeScope_Descendants, Uia.ControlTypeIs(UIA_CONTROLTYPE_ID.UIA_TabItemControlTypeId), TabsCache.Value), "finding the navigation rail");
        var nav = new List<Uia.Element>();
        foreach (var t in tabs)
        {
            var r = t.Bounds;
            if (!t.IsOffscreen && r.bottom - r.top > 40 && r.right - r.left > 40 && r.left - wr.left < 190) nav.Add(t);
        }
        nav.Sort((a, b) => a.Bounds.top.CompareTo(b.Bounds.top));
        if (nav.Count == 0) return false;
        var p = nav[0].Pattern<IUIAutomationSelectionItemPattern>(UIA_PATTERN_ID.UIA_SelectionItemPatternId);
        if (p is null) return false;
        Uia.Call(() => { if (!(bool)p.CurrentIsSelected) p.Select(); return 0; }, "selecting the Stability Test tab");
        return true;
    }

    internal Uia.Element? FindStartButton()
    {
        var btns = Uia.Call(() => Win.FindAll(TreeScope.TreeScope_Descendants, Uia.NameIs("START", false), ButtonsCache.Value), "finding START");
        foreach (var b in btns)
        {
            var r = b.Bounds;
            if (b.ControlType == UIA_CONTROLTYPE_ID.UIA_ButtonControlTypeId && !b.IsOffscreen && b.IsEnabled && r.bottom - r.top > 20 && r.right - r.left > 60)
                return b;
        }
        return null;
    }

    internal void PressStart(Uia.Element start) => Uia.Call(() => { start.Pattern<IUIAutomationInvokePattern>(UIA_PATTERN_ID.UIA_InvokePatternId)?.Invoke(); return 0; }, "pressing START");

    internal void Close()
    {
        try
        {
            var wp = Uia.Call(() => Win.Pattern<IUIAutomationWindowPattern>(UIA_PATTERN_ID.UIA_WindowPatternId), "closing the window");
            if (wp is not null) Uia.Call(() => { wp.Close(); return 0; }, "closing the window");
        }
        catch (UiaFailure) { }
    }

    static readonly Lazy<IUIAutomationCacheRequest> TabsCache = new(() => Uia.Cache(new[] { UIA_PROPERTY_ID.UIA_BoundingRectanglePropertyId, UIA_PROPERTY_ID.UIA_IsOffscreenPropertyId }, new[] { UIA_PATTERN_ID.UIA_SelectionItemPatternId }, full: true));
}
