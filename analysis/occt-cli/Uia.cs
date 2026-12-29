using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Com;
using Windows.Win32.UI.Accessibility;

// UI Automation through the operating system's own client (UIAutomationCore.dll, COM, via
// CsWin32 source-generated interop) instead of the managed System.Windows.Automation client.
// Same calls as before, so the behaviour is the same; two differences are deliberate:
//   - no Windows desktop framework is needed, so the executable carries no WPF/WinForms
//     native files and needs no loose DLLs;
//   - every Find reads the properties of its whole result set in one cross-process round trip
//     (a cache request) where the managed client made one call per property.
internal static class Uia
{
    // "UIAutomation Client Central Class" (UIAutomationCore.dll, part of Windows)
    static readonly Guid ClsidCUIAutomation = new("ff48dba4-60ef-4201-aa87-54103eef594e");
    static IUIAutomation? _automation;
    static readonly object _gate = new();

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
                return _automation = uia;
            }
        }
    }

    // What a Find reads for every element it returns. full = the elements stay usable for patterns.
    internal static IUIAutomationCacheRequest Cache(UIA_PROPERTY_ID[] properties, UIA_PATTERN_ID[]? patterns, bool full)
    {
        var cr = Automation.CreateCacheRequest();
        cr.TreeScope = TreeScope.TreeScope_Element;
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
}
