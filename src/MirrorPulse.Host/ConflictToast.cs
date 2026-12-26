using System.Xml.Linq;
using MirrorPulse.Core.Conflicts;
using MirrorPulse.Core.Localization;

namespace MirrorPulse.Host;

internal static class ConflictToast
{
    public static string Render(Guid conflictId, string relativePath, ProductText text)
    {
        string target = ConflictNavigation.Create(conflictId).AbsoluteUri;
        XElement Line(string value) => new("text", new XAttribute("lang", text.Locale.Value), value);
        var binding = new XElement("binding", new XAttribute("template", "ToastGeneric"),
            Line(text.Get("Notice.Title")), Line(text.Format("Notice.Body", text.LeftToRight(relativePath))));
        var action = new XElement("action", new XAttribute("activationType", "protocol"),
            new XAttribute("arguments", target), new XAttribute("content", text.Get("Notice.Open")));
        return new XElement("toast", new XAttribute("activationType", "protocol"), new XAttribute("launch", target),
            new XElement("visual", binding), new XElement("actions", action)).ToString(SaveOptions.DisableFormatting);
    }
}
