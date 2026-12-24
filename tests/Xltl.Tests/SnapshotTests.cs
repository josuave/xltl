using Xltl.Protocol;
using Xunit;
using static Xltl.Tests.FakeAgent;

namespace Xltl.Tests;

using ElementInfo = Xltl.Protocol.ElementInfo;

public class SnapshotTests
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(400);

    internal static ElementInfo E(string type, string name = "", string id = "", string value = "", bool enabled = true,
        bool focused = false, int toggle = -1, double x = 0) => new()
    {
        ControlType = type, Name = name, AutomationId = id, Value = value, IsEnabled = enabled, HasKeyboardFocus = focused,
        ToggleState = toggle, Bounds = new Rect { X = x, Y = 0, Width = 10, Height = 10 },
    };

    internal static SnapshotNode N(ElementInfo e, int index, params SnapshotNode[] children)
    {
        var n = new SnapshotNode { Element = e, Index = index };
        n.Children.AddRange(children);
        return n;
    }

    /// <summary>A small Notepad-like window: menu, an unnamed pane wrapping a text box and a button with a label.</summary>
    internal static SnapshotReply Notepad()
    {
        var reply = new SnapshotReply();
        reply.Roots.Add(N(E("Window", "Untitled - Notepad", id: "Main"), 0,
            N(E("MenuBar", "Application"), 0,
                N(E("MenuItem", "File"), 0),
                N(E("MenuItem", "Edit"), 1)),
            N(E("Pane"), 1,
                N(E("Edit", "Text editor", id: "Editor", value: "hello", focused: true), 0),
                N(E("Button", "Save", enabled: false), 2,
                    N(E("Text", "Save"), 0))),
            N(E("CheckBox", "Word wrap", toggle: 1), 3)));
        return reply;
    }

    [Fact]
    public async Task App_snapshot_renders_an_aria_style_tree_with_refs()
    {
        var agent = new FakeAgent { Snapshot = Notepad() };
        var snap = await new App(agent, 42, Short).SnapshotAsync();

        Assert.Equal("""
            - window "Untitled - Notepad" [ref=e1] [id="Main"]:
              - menubar "Application" [ref=e2]:
                - menuitem "File" [ref=e3]
                - menuitem "Edit" [ref=e4]
              - edit "Text editor" [ref=e5] [id="Editor"] [value="hello"] [focused]
              - button "Save" [ref=e6] [disabled]
              - checkbox "Word wrap" [ref=e7] [checked]

            """.ReplaceLineEndings(), snap.ToString().ReplaceLineEndings());
        Assert.False(snap.Truncated);
        var request = Assert.Single(agent.SnapshotRequests);
        Assert.Equal(42, request.Selector.ProcessId);
        Assert.Empty(request.Selector.Steps);
    }

    [Fact]
    public async Task Refs_resolve_to_nodes_with_positional_locators()
    {
        var snap = await new App(new FakeAgent { Snapshot = Notepad() }, 42, Short).SnapshotAsync();

        var save = snap.Find("e6");
        Assert.NotNull(save);
        Assert.Equal("Save", save.Element.Name);
        Assert.Equal("App(42).MainWindow.Nth(0).Child(1).Child(2)", save.Locator.ToString());
        Assert.Same(save, snap.Find("[ref=E6]"));
        Assert.Null(snap.Find("e99"));

        // The unnamed pane is in the tree but has no ref, and the label inside the button is folded into it.
        Assert.Equal(9, snap.Nodes.Count());
        Assert.Equal(7, snap.Nodes.Count(n => n.Ref is not null));
        Assert.Equal("Pane", save.Parent!.Element.ControlType);
        Assert.Null(save.Parent.Ref);
    }

    [Fact]
    public async Task Locator_snapshot_waits_for_its_element_and_roots_at_it()
    {
        var reply = new SnapshotReply();
        reply.Roots.Add(N(E("Group", "Options"), 0, N(E("RadioButton", "Fast"), 0)));
        var agent = new FakeAgent { Snapshot = reply }.Returns([], [El("Options")]);

        var group = new App(agent, 42, Short).MainWindow.GetByName("Options");
        var snap = await group.SnapshotAsync(new SnapshotOptions { Timeout = TimeSpan.FromSeconds(2), MaxDepth = 3, MaxNodes = 50, IncludeOffscreen = true });

        Assert.Equal("App(42).MainWindow.GetByName(\"Options\").Child(0)", snap.Find("e2")!.Locator.ToString());
        var request = Assert.Single(agent.SnapshotRequests);
        Assert.Equal((3, 50, true, 1), (request.MaxDepth, request.MaxNodes, request.IncludeOffscreen, request.MaxRoots));
        Assert.Equal(2, request.Selector.Steps.Count);
    }

    [Fact]
    public async Task Locator_snapshot_is_strict()
    {
        var agent = new FakeAgent { Snapshot = Notepad() }.Returns([El("A"), El("A")]);
        await Assert.ThrowsAsync<StrictModeViolationException>(() => new App(agent, 42, Short).MainWindow.GetByName("A").SnapshotAsync());
        Assert.Empty(agent.SnapshotRequests);
    }

    [Fact]
    public async Task Truncation_is_shown()
    {
        var reply = new SnapshotReply { Truncated = true };
        var list = N(E("List", "Files"), 0);
        list.ChildrenTruncated = true;
        reply.Roots.Add(N(E("Window", "Explorer"), 0, list));

        var snap = await new App(new FakeAgent { Snapshot = reply }, 42, Short).SnapshotAsync();

        Assert.Equal("""
            - window "Explorer" [ref=e1]:
              - list "Files" [ref=e2]:
                - ...
            # Snapshot cut at its node limit: some elements are missing.

            """.ReplaceLineEndings(), snap.ToString().ReplaceLineEndings());
        Assert.True(snap.Find("e2")!.ChildrenTruncated);
    }

    [Fact]
    public async Task Text_is_quoted_and_shortened()
    {
        var reply = new SnapshotReply();
        reply.Roots.Add(N(E("Document", "Say \"hi\"\nthen \\ go", value: new string('x', 200)), 0));

        var text = (await new App(new FakeAgent { Snapshot = reply }, 42, Short).SnapshotAsync()).ToString();

        Assert.StartsWith("- document \"Say \\\"hi\\\"\\nthen \\\\ go\" [ref=e1] [value=\"xxx", text);
        Assert.Contains("x…\"]", text);
    }

    [Fact]
    public async Task A_lone_line_break_value_is_shown_as_empty()
    {
        var reply = new SnapshotReply();
        var edit = E("Edit", "Characters to copy :", value: "xltl\r");
        edit.Text = "xltl";
        reply.Roots.Add(N(E("Window", "Character Map"), 0, N(edit, 0), N(E("Edit", "Empty", value: "\r"), 1)));

        var text = (await new App(new FakeAgent { Snapshot = reply }, 42, Short).SnapshotAsync()).ToString();

        Assert.Contains("- edit \"Characters to copy :\" [ref=e2] [value=\"xltl\\r\"] [text=\"xltl\"]\n".ReplaceLineEndings(), text.ReplaceLineEndings());
        Assert.Contains("- edit \"Empty\" [ref=e3]\n".ReplaceLineEndings(), text.ReplaceLineEndings());
    }

    [Fact]
    public void Child_steps_format_without_nth()
    {
        var loc = new App(new FakeAgent(), 42, Short).MainWindow.ChildAt(3).ChildAt(0);
        Assert.Equal("App(42).MainWindow.Child(3).Child(0)", loc.ToString());
        Assert.All(loc.Selector.Steps.Skip(1), s => Assert.Equal(SelectorKind.Child, s.Kind));
    }
}
