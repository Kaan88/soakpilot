using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Com;
using Windows.Win32.UI.Accessibility;

// UI Automation through the operating system's own client (UIAutomationCore.dll, COM, via
// CsWin32 source-generated interop). Same calls as before, so the behaviour is the same; the
// differences are deliberate:
//   - no Windows desktop framework is needed, so the executable carries no WPF/WinForms
//     native files and needs no loose DLLs;
//   - every Find reads the properties of its whole result set in one cross-process round trip
//     (a cache request) where the managed client made one call per property;
//   - every call into OCCT's UI thread is bounded (IUIAutomation2 timeouts plus Call(): the
//     call runs on its own thread and the caller gets a UiaFailure after a fixed wait), because
//     a CPU-heavy test starves that thread and a plain call can block for minutes.
internal static class Uia
{
    // "UIAutomation Client Central Class" (UIAutomationCore.dll, part of Windows)
    static readonly Guid ClsidCUIAutomation = new("ff48dba4-60ef-4201-aa87-54103eef594e");
    static IUIAutomation? _automation;
    static readonly object _gate = new();
    static int _inFlight;

    internal static IUIAutomation Automation
    {
        get
        {
            lock (_gate)
            {
                if (_automation is not null) return _automation;
                // S_FALSE (already initialised) and RPC_E_CHANGED_MODE (STA thread) are both fine here
                PInvoke.CoInitializeEx(COINIT.COINIT_MULTITHREADED);
                PInvoke.CoCreateInstance(ClsidCUIAutomation, null, CLSCTX.CLSCTX_INPROC_SERVER, out IUIAutomation uia).ThrowOnFailure();
                // The IUIAutomation2 timeouts stay at UIA's own defaults: shorter ones made reads that
                // merely took a few seconds fail with E_FAIL (measured 2026-12-30) and the failures
                // that remain are the provider's, not the timeout's. A read is bounded by the run
                // loop instead: asynchronous, abandoned after ReadAbandonMs, never holding up stop
                // requests or the timeout.
                return _automation = uia;
            }
        }
    }

    // How long the caller waits for one UI Automation call made through Call(); Start() does not
    // wait at all (the caller polls the task), so the run loop is never held up by a read.
    internal const int CallTimeoutMs = 8000;

    // At most this many UI Automation calls at once: one may sit blocked in a starved provider
    // while a later one still gets through when OCCT's UI thread gets a time slice.
    internal const int InFlightLimit = 2;

    // The limit is reached: no new call is started (it would only queue up)
    internal static bool Busy => Volatile.Read(ref _inFlight) >= InFlightLimit;

    // All UI Automation calls run on ONE persistent worker thread (one apartment, one connection
    // to OCCT's provider, calls in sequence - what the previous managed client did and what this
    // provider answers reliably). Only while that worker is stuck in a call does an overflow
    // thread take the next one, so a starved UI thread delays reads but never blocks the loop.
    static readonly BlockingCollection<Action> _queue = new();
    static Thread? _worker;
    static int _workerBusy;
    static void EnsureWorker()
    {
        if (_worker is not null) return;
        // an STA worker, like the managed client this replaces ran on
        _worker = new Thread(() =>
        {
            PInvoke.CoInitializeEx(COINIT.COINIT_APARTMENTTHREADED);
            foreach (var action in _queue.GetConsumingEnumerable())
            {
                Interlocked.Exchange(ref _workerBusy, 1);
                try { action(); } finally { Interlocked.Exchange(ref _workerBusy, 0); }
            }
        }) { IsBackground = true, Name = "uia-worker" };
        _worker.Start();
    }
    static void RunOnFreshThread(Action body)
    {
        var t = new Thread(() => { try { PInvoke.CoInitializeEx(COINIT.COINIT_APARTMENTTHREADED); body(); } catch { } }) { IsBackground = true, Name = "uia-overflow" };
        t.Start();
    }

    // Starts one UI Automation call without waiting for it. The task faults with a UiaFailure
    // (never anything else); a call that stays blocked counts against the limit until it returns.
    // The caller polls IsCompleted and must abandon it after a while.
    internal static Task<T> Start<T>(Func<T> call, string what)
    {
        var done = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Increment(ref _inFlight);
        void Body()
        {
            try { done.SetResult(call()); }
            catch (Exception ex) { done.SetException(ToFailure(ex, what)); }
            finally { Interlocked.Decrement(ref _inFlight); }
        }
        EnsureWorker();
        if (Volatile.Read(ref _workerBusy) == 1) RunOnFreshThread(Body); else _queue.Add(Body);
        return Continue(done.Task);
        static async Task<T> Continue(Task<object?> inner) => (T)await inner.ConfigureAwait(false);
    }

    // Runs one UI Automation call on its own thread and waits at most CallTimeoutMs. Throws
    // UiaFailure on a timeout or a COM error; a thread that is still blocked then is left to
    // finish on its own and counts against the limit until it does.
    internal static T Call<T>(Func<T> call, string what)
    {
        if (Busy) throw new UiaFailure($"{what}: the previous UI Automation call has not returned yet", 0, true);
        var task = Start(call, what);
        bool answered;
        try { answered = task.Wait(CallTimeoutMs); }
        catch (AggregateException ae) { throw ae.InnerException ?? ae; }
        if (!answered) throw new UiaFailure($"{what}: no answer within {CallTimeoutMs / 1000.0:N0} s", 0, true);
        return task.Result;
    }

    static UiaFailure ToFailure(Exception e, string what) => e is UiaFailure f ? f : new UiaFailure($"{what}: {e.GetType().Name}: {e.Message}", e.HResult, false);

    // What a Find reads for every element it returns. full = the elements stay usable for patterns.
    internal static IUIAutomationCacheRequest Cache(UIA_PROPERTY_ID[] properties, UIA_PATTERN_ID[]? patterns, bool full, TreeScope scope = TreeScope.TreeScope_Element)
    {
        var cr = Automation.CreateCacheRequest();
        cr.TreeScope = scope;
        cr.AutomationElementMode = full ? AutomationElementMode.AutomationElementMode_Full : AutomationElementMode.AutomationElementMode_None;
        foreach (var p in properties) cr.AddProperty(p);
        if (patterns is not null) foreach (var p in patterns) cr.AddPattern(p);
        return cr;
    }

    internal static IUIAutomationCondition True() => Automation.CreateTrueCondition();
    internal static IUIAutomationCondition ControlTypeIs(UIA_CONTROLTYPE_ID controlType) => Automation.CreatePropertyCondition(UIA_PROPERTY_ID.UIA_ControlTypePropertyId, (int)controlType);
    internal static IUIAutomationCondition NameIs(string name, bool ignoreCase) => ignoreCase
        ? Automation.CreatePropertyConditionEx(UIA_PROPERTY_ID.UIA_NamePropertyId, name, PropertyConditionFlags.PropertyConditionFlags_IgnoreCase)
        : Automation.CreatePropertyCondition(UIA_PROPERTY_ID.UIA_NamePropertyId, name);
    internal static IUIAutomationCondition And(IUIAutomationCondition a, IUIAutomationCondition b) => Automation.CreateAndCondition(a, b);

    // An element with the properties its Find cached; a property that was not cached is read live.
    internal sealed class Element
    {
        internal readonly IUIAutomationElement Raw;
        Element(IUIAutomationElement e) { Raw = e; }

        internal static Element FromHandle(IntPtr hwnd) => new(Automation.ElementFromHandle((HWND)hwnd));
        internal static Element Root() => new(Automation.GetRootElement());

        internal List<Element> FindAll(TreeScope scope, IUIAutomationCondition condition, IUIAutomationCacheRequest cache)
        {
            var arr = Raw.FindAllBuildCache(scope, condition, cache);
            int n = arr.Length;
            var list = new List<Element>(n);
            for (int i = 0; i < n; i++) list.Add(new Element(arr.GetElement(i)));
            return list;
        }

        static T Cached<T>(Func<T> cached, Func<T> current) { try { return cached(); } catch { return current(); } }

        internal string Name => Cached(() => Raw.CachedName.ToString(), () => Raw.CurrentName.ToString());
        internal UIA_CONTROLTYPE_ID ControlType => Cached(() => Raw.CachedControlType, () => Raw.CurrentControlType);
        internal bool IsEnabled => Cached(() => (bool)Raw.CachedIsEnabled, () => (bool)Raw.CurrentIsEnabled);
        internal bool IsOffscreen => Cached(() => (bool)Raw.CachedIsOffscreen, () => (bool)Raw.CurrentIsOffscreen);
        internal RECT Bounds => Cached(() => Raw.CachedBoundingRectangle, () => Raw.CurrentBoundingRectangle);
        // the element's window handle, when it is a window (0 otherwise)
        internal IntPtr WindowHandle => Cached(() => (IntPtr)Raw.CachedNativeWindowHandle, () => (IntPtr)Raw.CurrentNativeWindowHandle);

        // null = the element does not support the pattern
        internal T? Pattern<T>(UIA_PATTERN_ID id) where T : class
        {
            try { return Raw.GetCurrentPattern(id) as T; } catch { return null; }
        }
    }

    // ---- windows by title, without UI Automation (reads the window manager's caption: never waits for OCCT) ----
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder text, int max);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);

    internal static List<(IntPtr handle, string title)> VisibleWindows()
    {
        var list = new List<(IntPtr, string)>();
        EnumWindows((h, l) =>
        {
            if (!IsWindowVisible(h)) return true;
            var sb = new StringBuilder(256);
            if (GetWindowTextW(h, sb, sb.Capacity) > 0 && sb.Length > 0) list.Add((h, sb.ToString()));
            return true;
        }, IntPtr.Zero);
        return list;
    }
}
