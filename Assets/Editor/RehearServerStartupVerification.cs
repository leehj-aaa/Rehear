using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Rehear.Evc.Config;
using UnityEditor;
using UnityEngine;

// Explicit, edit-mode-only integration check. Never creates participant records.
[InitializeOnLoad]
internal static class RehearServerStartupVerification
{
    const string Request = "Temp/RehearServerStartupVerification.request";
    const string Result = "Temp/RehearServerStartupVerification.txt";
    const string BaseUrl = "http://127.0.0.1:8093";
    static bool running;
    static readonly HttpClient client = new HttpClient(new HttpClientHandler { UseProxy = false })
        { Timeout = TimeSpan.FromSeconds(120) };

    static RehearServerStartupVerification() { EditorApplication.update += Poll; }

    static void Poll()
    {
        if (running || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling ||
            EditorApplication.isUpdating || !File.Exists(Request)) return;
        var pdf = File.ReadAllText(Request).Trim();
        File.Delete(Request);
        Verify(pdf);
    }

    static void Log(string message) => File.AppendAllText(Result, message + Environment.NewLine);

    static async Task Ready() => await EvcEnvironmentConfig.EnsureLocalRecordingReadyAsync(CancellationToken.None);

    [Serializable] sealed class Health
    {
        public string source_revision;
        public bool slide_upload_unlimited;
        public int process_id;
    }
    [Serializable] sealed class Session
    {
        public string session_id;
        public string session_token;
    }
    static async Task<Health> GetHealth() => JsonUtility.FromJson<Health>(await client.GetStringAsync(BaseUrl + "/health"));

    static async void Verify(string pdf)
    {
        running = true;
        File.WriteAllText(Result, "START " + DateTime.UtcNow.ToString("O") + Environment.NewLine);
        try
        {
            if (EvcEnvironmentConfig.LocalRecordingBaseUrl.TrimEnd('/') != BaseUrl)
                throw new InvalidOperationException("A test URL override is active.");
            if (pdf == "ready")
            {
                await Ready();
                Log("PASS existing readiness check completed before participant registration.");
                return;
            }
            if (!File.Exists(pdf) || new FileInfo(pdf).Length <= 25 * 1024 * 1024)
                throw new InvalidOperationException("Select a real PDF larger than 25 MiB.");
            // Refuse to disturb a previously running backend, even in edit mode.
            if (System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
                .Any(endpoint => endpoint.Port == 8093))
                throw new InvalidOperationException("Port 8093 is already occupied. No process changed.");
            await Ready();
            var first = await GetHealth();
            var expected = (string)typeof(RehearLocalRecording).GetMethod("SourceRevision", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null);
            if (first.source_revision != expected || !first.slide_upload_unlimited)
                throw new InvalidOperationException("Ready backend did not match loaded code/capabilities.");
            Log("PASS cold startup, matching Python/C# source hashes, unlimited PDF capability");
            await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Ready()));
            if ((await GetHealth()).process_id != first.process_id)
                throw new InvalidOperationException("Healthy server was unnecessarily restarted.");
            Log("PASS three concurrent readiness checks reuse the same server");

            // Only stop the disposable backend created by this verification.
            using (var owned = System.Diagnostics.Process.GetProcessById(first.process_id))
            {
                owned.Kill();
                for (int i = 0; i < 50 && !owned.HasExited; i++) await Task.Delay(100);
                if (!owned.HasExited) throw new InvalidOperationException("Verification server did not stop.");
            }
            var root = Path.GetDirectoryName(Application.dataPath);
            using var stale = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = Path.Combine(root, "Server/AzureSpeech/.venv/Scripts/python.exe"),
                Arguments = "-c \"import server; server.LOADED_SOURCE_REVISION='outdated-verification'; server.main()\"",
                WorkingDirectory = Path.Combine(root, "Server/LocalRecording"),
                UseShellExecute = false, CreateNoWindow = true
            });
            Health old = null;
            for (int i = 0; i < 100; i++)
            {
                try { old = await GetHealth(); break; } catch (HttpRequestException) { }
                await Task.Delay(200);
            }
            if (old?.source_revision != "outdated-verification")
                throw new InvalidOperationException("Stale server fixture did not start.");
            await Ready();
            var replacement = await GetHealth();
            if (replacement.process_id == old.process_id || replacement.source_revision != expected)
                throw new InvalidOperationException("Outdated server was not replaced.");
            Log("PASS outdated running server automatically replaced before study");

            for (int attempt = 1; attempt <= 3; attempt++)
            {
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                using var form = new MultipartFormDataContent();
                form.Add(new StringContent("Startup verification - no participant"), "presentation_title");
                form.Add(new StringContent("true"), "independent_reactions");
                form.Add(new StringContent("10"), "audience_count");
                using var file = File.OpenRead(pdf);
                var content = new StreamContent(file);
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
                form.Add(content, "slide_file", "verification.pdf");
                using var start = await client.PostAsync(BaseUrl + "/odi/xreal_rehear/evc/smart-start", form);
                if (!start.IsSuccessStatusCode)
                    throw new InvalidOperationException("Actual PDF startup HTTP " + (int)start.StatusCode);
                var session = JsonUtility.FromJson<Session>(await start.Content.ReadAsStringAsync());
                using var delete = new HttpRequestMessage(HttpMethod.Delete, BaseUrl + "/odi/xreal_rehear/evc/sessions/" + session.session_id);
                delete.Headers.Add("X-EVC-Session-Token", session.session_token);
                using var deleted = await client.SendAsync(delete);
                deleted.EnsureSuccessStatusCode();
                Log("PASS actual PDF " + new FileInfo(pdf).Length + " bytes, start " + attempt + " HTTP 200 in " + elapsed.Elapsed.TotalSeconds.ToString("F2") + "s, disposable session removed");
                if (elapsed.Elapsed.TotalSeconds >= 30) throw new InvalidOperationException("PDF exceeded Unity's 30 second startup budget.");
            }
            Log("PASS ALL. Current server left ready. Participant records untouched.");
        }
        catch (Exception error) { Log("FAIL " + error); }
        finally { running = false; }
    }
}
