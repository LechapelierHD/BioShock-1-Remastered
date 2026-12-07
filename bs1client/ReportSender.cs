using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace Bs1.AP.Client;

/// <summary>Envoie un rapport au salon Discord du développeur (webhook embarqué depuis report_webhook.txt).</summary>
static class ReportSender
{
    const long MaxUpload = 8 * 1024 * 1024;
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    public static bool Configured => Url() != null;

    static Uri? Url()
    {
        /* Variable d'environnement : pour tester sans reconstruire le client. */
        var text = Environment.GetEnvironmentVariable("BS1_REPORT_WEBHOOK") ?? "";
        var local = text.StartsWith("http://127.0.0.1:", StringComparison.Ordinal);
        if (text.Length == 0)
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("report_webhook.txt");
            if (stream == null)
                return null;
            using var reader = new StreamReader(stream);
            text = reader.ReadToEnd();
        }
        text = text.Trim();
        if (!local && !text.StartsWith("https://discord.com/api/webhooks/", StringComparison.Ordinal))
            return null;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) ? uri : null;
    }

    /// <returns>null si envoyé, sinon la raison de l'échec (jamais l'adresse du webhook).</returns>
    public static async Task<string?> Send(ReportEntry entry)
    {
        var url = Url();
        if (url == null)
            return "envoi non configuré";
        try
        {
            var data = await File.ReadAllBytesAsync(ReportStore.PathOf(entry));
            if (data.Length > MaxUpload)
                data = WithoutAttachments(data);
            if (data.Length > MaxUpload)
                return "rapport trop gros";
            var content = entry.Summary.Length > 1900 ? entry.Summary[..1900] + "…" : entry.Summary;
            /* Salon forum : « thread_name » ouvre un post par rapport (un ticket). Un salon texte le refuse (400) :
               on renvoie alors un simple message. */
            var title = "[" + entry.Id + "] " + entry.Title;
            if (title.Length > 100)
                title = title[..100];
            var status = await Post(url, entry.Id, data, content, title);
            if (status == 400)
                status = await Post(url, entry.Id, data, content, null);
            return status is >= 200 and < 300 ? null : "HTTP " + status;
        }
        catch (TaskCanceledException)
        {
            return "délai dépassé";
        }
        catch (HttpRequestException)
        {
            return "pas de connexion";
        }
        catch (Exception ex)
        {
            return ex.GetType().Name;
        }
    }

    static async Task<int> Post(Uri url, string id, byte[] zip, string content, string? thread)
    {
        /* allowed_mentions vide : le texte d'un joueur ne peut pas notifier @everyone. */
        var payload = new Dictionary<string, object>
        {
            ["content"] = content,
            ["allowed_mentions"] = new { parse = Array.Empty<string>() },
        };
        if (thread != null)
            payload["thread_name"] = thread;
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"), "payload_json");
        form.Add(new ByteArrayContent(zip), "files[0]", id + ".zip");
        using var reply = await Http.PostAsync(url, form);
        return (int)reply.StatusCode;
    }

    static byte[] WithoutAttachments(byte[] zip)
    {
        using var output = new MemoryStream();
        using (var source = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
        using (var target = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in source.Entries.Where(e => !e.FullName.StartsWith("pieces-jointes/", StringComparison.Ordinal)))
            {
                using var from = entry.Open();
                using var to = target.CreateEntry(entry.FullName).Open();
                from.CopyTo(to);
            }
        }
        return output.ToArray();
    }
}
