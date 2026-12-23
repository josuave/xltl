using System.Text;
using ModelContextProtocol.Protocol;

namespace Xltl.Mcp;

/// <summary>Builds a tool result: markdown sections (like Playwright MCP's "Ran code" and snapshot), plus optional images.</summary>
internal sealed class Response
{
    private readonly StringBuilder _text = new();
    private readonly List<ContentBlock> _images = [];

    public Response Line(string text)
    {
        _text.AppendLine(text);
        return this;
    }

    public Response Section(string title, string body)
    {
        if (_text.Length > 0) _text.AppendLine();
        _text.Append("### ").AppendLine(title).AppendLine(body.TrimEnd());
        return this;
    }

    public Response Code(string code, string title = "Ran") =>
        Section(title, $"```csharp\n{code.TrimEnd()}\n```");

    public Response Snapshot(SnapshotScope scope, UiSnapshot snapshot)
    {
        var text = snapshot.ToString();
        if (text.Length == 0)
            text = scope.IsDesktop ? "# The desktop shows nothing." : "# The app has no windows on screen. It may still be starting, be minimized, or have exited.\n";
        return Section($"Snapshot of {scope.Description}", $"```yaml\n{text.TrimEnd()}\n```");
    }

    public Response Image(byte[] png)
    {
        _images.Add(ImageContentBlock.FromBytes(png, "image/png"));
        return this;
    }

    public CallToolResult Build(bool isError = false)
    {
        var content = new List<ContentBlock>();
        if (_text.Length > 0) content.Add(new TextContentBlock { Text = _text.ToString().TrimEnd() });
        content.AddRange(_images);
        return new CallToolResult { Content = content, IsError = isError };
    }

    public static CallToolResult Error(string message) => new Response().Line(message).Build(isError: true);
}
