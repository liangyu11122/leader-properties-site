using System.Net;
using System.Text;
using MimeKit;
using PropertySite.Api.Domain;
using PropertySite.Api.Options;

namespace PropertySite.Api.Mail;

/// <summary>Turns a queued <see cref="OutboxMessage"/> into a MIME message. All header values go through MimeKit's address/subject APIs and are stripped of CR/LF.</summary>
public static class MailComposer
{
    public static string OneLine(string? s) => (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();

    public static IEnumerable<string> SplitAddresses(string? list) =>
        (list ?? "").Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static MimeMessage Build(OutboxMessage m, MailOptions o, string? attachmentFolder)
    {
        var msg = new MimeMessage();
        msg.From.Add(new MailboxAddress(OneLine(o.FromName), o.FromAddress));

        var originalTo = string.Join("; ", SplitAddresses(m.To));
        var originalCc = string.Join("; ", SplitAddresses(m.Cc));
        var redirected = !string.IsNullOrWhiteSpace(o.RedirectAllTo);

        if (redirected)
        {
            foreach (var a in SplitAddresses(o.RedirectAllTo)) msg.To.Add(MailboxAddress.Parse(a));
            msg.Headers.Add("X-Original-To", OneLine(originalTo));
            if (originalCc.Length > 0) msg.Headers.Add("X-Original-Cc", OneLine(originalCc));
        }
        else
        {
            foreach (var a in SplitAddresses(m.To)) if (MailboxAddress.TryParse(a, out var mb)) msg.To.Add(mb);
            foreach (var a in SplitAddresses(m.Cc)) if (MailboxAddress.TryParse(a, out var mb)) msg.Cc.Add(mb);
        }
        if (msg.To.Count == 0) throw new InvalidOperationException("Message has no valid recipient.");

        if (!string.IsNullOrWhiteSpace(m.ReplyTo) && MailboxAddress.TryParse(m.ReplyTo.Trim(), out var reply))
            msg.ReplyTo.Add(string.IsNullOrWhiteSpace(m.ReplyToName) ? reply : new MailboxAddress(OneLine(m.ReplyToName), reply.Address));

        msg.Subject = (redirected ? "[TEST] " : "") + OneLine(m.Subject);

        var text = m.TextBody;
        var html = m.HtmlBody;
        if (redirected)
        {
            var note = $"TEST MODE: this message would have been sent to: {originalTo}" + (originalCc.Length > 0 ? $" (cc: {originalCc})" : "");
            text = note + "\n\n" + text;
            html = $"<p style=\"background:#fff3cd;padding:8px;border:1px solid #e0c36a\"><b>TEST MODE</b>: this message would have been sent to: {WebUtility.HtmlEncode(originalTo)}{(originalCc.Length > 0 ? " (cc: " + WebUtility.HtmlEncode(originalCc) + ")" : "")}</p>" + html;
        }

        var body = new BodyBuilder { TextBody = text, HtmlBody = html };
        foreach (var a in OutboxService.ReadAttachments(m))
        {
            var path = attachmentFolder == null ? null : Path.Combine(attachmentFolder, a.StoredName);
            if (path == null || !File.Exists(path)) throw new FileNotFoundException($"Attachment '{a.FileName}' is missing from the outbox store.");
            body.Attachments.Add(a.FileName, File.ReadAllBytes(path), ContentType.Parse(a.ContentType));
        }
        msg.Body = body.ToMessageBody();
        return msg;
    }
}
