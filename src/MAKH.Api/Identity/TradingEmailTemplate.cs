using System.Text.Encodings.Web;
using System.Text.RegularExpressions;

namespace MAKH.Api.Identity;

internal static partial class TradingEmailTemplate
{
    internal static string Render(string subject, string message, Uri? action = null)
    {
        var headline = HtmlEncoder.Default.Encode(subject);
        var body = HtmlEncoder.Default.Encode(message.ReplaceLineEndings("\n")).Replace("&#xA;", "<br>");
        body = CodePattern().Replace(body, """<strong style="font-family:monospace;font-size:22px;letter-spacing:4px;color:#152638">$1</strong>""");
        var button = action is null ? "" : $"""
            <p style="margin:24px 0 0"><a href="{HtmlEncoder.Default.Encode(action.AbsoluteUri)}"
              style="display:inline-block;background:#b74508;color:#fff;padding:12px 18px;border-radius:6px;text-decoration:none;font-weight:bold">Verify your request</a></p>
            """;
        return $$"""
            <!doctype html>
            <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>{{headline}}</title></head>
            <body style="margin:0;background:#eef2f6;color:#152638;font-family:Arial,Helvetica,sans-serif">
              <table role="presentation" width="100%" cellspacing="0" cellpadding="0" style="background:#eef2f6">
                <tr><td align="center" style="padding:24px 12px">
                  <table role="presentation" width="100%" cellspacing="0" cellpadding="0" style="max-width:600px;background:#fff;border:1px solid #dce4ed;border-radius:12px">
                    <tr><td style="background:#0c1723;border-bottom:4px solid #f58231;padding:20px 28px;color:#fff;font-weight:bold">
                      <img src="https://makhtradindemo.makh.ng/portal/makh-trading-logo.png" width="168" alt="MAKH Trading" style="display:block;width:168px;max-width:100%;height:auto;border:0">
                    </td></tr>
                    <tr><td style="padding:28px">
                      <h1 style="margin:0 0 16px;font-size:24px;line-height:1.25">{{headline}}</h1>
                      <p style="margin:0;font-size:16px;line-height:1.6">{{body}}</p>
                      {{button}}
                    </td></tr>
                    <tr><td style="padding:18px 28px;border-top:1px solid #dce4ed;font-size:13px;line-height:1.5;color:#475569">
                      MAKH Trading &middot; Account notification<br>
                      Never share your password or one-time codes.
                    </td></tr>
                  </table>
                </td></tr>
              </table>
            </body></html>
            """;
    }

    [GeneratedRegex(@"(?<![\w#])([0-9]{6})(?!\w)", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}
