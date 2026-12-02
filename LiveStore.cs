// LiveStore — assiste lives de parceiros do RubinOT na Twitch em segundo plano (Chrome/Edge headless).
// Fala apenas com twitch.tv. Sem telemetria, sem auto-update, sem servidor local aberto.
// Compilar: build.bat (usa o csc.exe do .NET Framework que já vem no Windows).
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LiveStore
{
    // ───────────────────────── JSON ─────────────────────────
    static class Json
    {
        static readonly JavaScriptSerializer S = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 512 };
        public static object Parse(string s) { return S.DeserializeObject(s); }
        public static string Ser(object o) { return S.Serialize(o); }
        public static object Get(object o, params string[] path)
        {
            foreach (var p in path)
            {
                var d = o as Dictionary<string, object>;
                if (d == null || !d.TryGetValue(p, out o)) return null;
            }
            return o;
        }
        public static string Str(object o, params string[] path)
        {
            var v = Get(o, path);
            return v == null ? null : Convert.ToString(v, CultureInfo.InvariantCulture);
        }
        public static object[] Arr(object o, params string[] path)
        {
            return (Get(o, path) as object[]) ?? new object[0];
        }
    }

    // ───────────────────────── Paths / Log / Config ─────────────────────────
    static class App
    {
        public static readonly string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiveStore");
        public static readonly string Profile = Path.Combine(Data, "perfil");
        public static readonly string LogFile = Path.Combine(Data, "livestore.log");
        public static readonly string ConfigFile = Path.Combine(Data, "config.json");
        static readonly object logLock = new object();
        public static readonly ConcurrentQueue<string> UiLog = new ConcurrentQueue<string>();

        public static void Log(string msg)
        {
            var line = "[" + DateTime.Now.ToString("dd/MM HH:mm:ss") + "] " + msg;
            UiLog.Enqueue(line);
            lock (logLock)
            {
                try
                {
                    if (File.Exists(LogFile) && new FileInfo(LogFile).Length > 1000000)
                    {
                        File.Copy(LogFile, LogFile + ".old", true);
                        File.Delete(LogFile);
                    }
                    File.AppendAllText(LogFile, line + Environment.NewLine, Encoding.UTF8);
                }
                catch { }
            }
        }
    }

    class Config
    {
        public string Team = "rubinot";
        public List<string> Canais = new List<string>();
        public List<string> Favoritos = new List<string>();
        public List<string> Ignorar = new List<string>();
        public bool SoTibia = true;
        public int ChecarSeg = 60;
        public string Navegador = "";

        // Lista de canais de drops do RubinOT (copiada da lista do app original, sem canais "boost" e sem o canal oculto).
        public static readonly string[] CanaisPadrao = {
            "camilakruso","miguelnutt","pagodines","phmartins7","eleventv_","raikess_","nimbolasxd","mestrezennn","stepsjoga",
            "zuzutv1","daarklyn","mtsgamertv","settzzofc","kikobortolotti","gidjahtv","estefanokotona","tomziinhoc","quarentazord",
            "fellowlive","vieiraah_","proxmp4","henry_foltz","ofamosodoidao","vampiromorgoth","kissmell","joreltibiano","japabigodin",
            "dglk_","foxxlee","prikles_catarina","powo_thegust","caunfps","arthmooca","daanquaresma","theschneiderr","vovohzera",
            "diegovick","kenotvzz","paulynhatv","coffezerah","teslat","thiiago_dashow01","coud_z","l0ganzin","mtstibia","minghetto",
            "sacave81","guidoparamax","rubini","kekedepatinete","pacifistatibiano","brederodess","cateroide","leozindesumilde",
            "decapatriot","lethalmyk","dgagoniado","tuufaotv","projeto0337","whois_ruiz","darkrjota","raikezerah"
        };

        public static Config Load()
        {
            var c = new Config();
            if (!File.Exists(ConfigPath)) { c.Canais.AddRange(CanaisPadrao); c.Save(); return c; }
            try
            {
                var o = Json.Parse(File.ReadAllText(ConfigPath, Encoding.UTF8));
                c.Team = Json.Str(o, "team") ?? "rubinot";
                c.Canais = Lst(o, "canais");
                c.Favoritos = Lst(o, "favoritos");
                c.Ignorar = Lst(o, "ignorar");
                var st = Json.Get(o, "soTibia"); if (st is bool) c.SoTibia = (bool)st;
                int n; if (int.TryParse(Json.Str(o, "checarSeg"), out n)) c.ChecarSeg = Math.Min(3600, Math.Max(20, n));
                c.Navegador = Json.Str(o, "navegador") ?? "";
            }
            catch (Exception e)
            {
                // JSON inválido (ex.: salvando no Notepad): mantém a última config boa em vez de zerar favoritos/ignorar
                App.Log("config.json inválido, usando a última versão válida: " + e.Message);
                if (lastGood != null) return lastGood;
                c.Canais.AddRange(CanaisPadrao);
            }
            lastGood = c;
            return c;
        }
        static Config lastGood;
        static string ConfigPath { get { return App.ConfigFile; } }
        static List<string> Lst(object o, string k)
        {
            return Json.Arr(o, k).Select(x => Convert.ToString(x).Trim().ToLowerInvariant()).Where(x => x.Length > 0).Distinct().ToList();
        }
        public void Save()
        {
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  \"team\": " + Json.Ser(Team) + ",\n");
            sb.Append("  \"soTibia\": " + (SoTibia ? "true" : "false") + ",\n");
            sb.Append("  \"checarSeg\": " + ChecarSeg + ",\n");
            sb.Append("  \"navegador\": " + Json.Ser(Navegador) + ",\n");
            sb.Append("  \"favoritos\": " + Json.Ser(Favoritos) + ",\n");
            sb.Append("  \"ignorar\": " + Json.Ser(Ignorar) + ",\n");
            sb.Append("  \"canais\": [\n    " + string.Join(",\n    ", Canais.Select(Json.Ser)) + "\n  ]\n}\n");
            File.WriteAllText(ConfigPath, sb.ToString(), new UTF8Encoding(false));
        }
    }

    // ───────────────────────── Job object (Chrome morre junto com o app) ─────────────────────────
    static class Job
    {
        [StructLayout(LayoutKind.Sequential)]
        struct BASIC { public long a, b; public uint LimitFlags; public UIntPtr c, d; public uint e; public UIntPtr f; public uint g, h; }
        [StructLayout(LayoutKind.Sequential)]
        struct IOC { public ulong a, b, c, d, e, f; }
        [StructLayout(LayoutKind.Sequential)]
        struct EXT { public BASIC Basic; public IOC Io; public UIntPtr a, b, c, d; }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr a, string n);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetInformationJobObject(IntPtr job, int cls, ref EXT info, uint len);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr proc);
        static IntPtr handle = IntPtr.Zero;

        public static void Add(Process p)
        {
            try
            {
                if (handle == IntPtr.Zero)
                {
                    handle = CreateJobObject(IntPtr.Zero, null);
                    var info = new EXT();
                    info.Basic.LimitFlags = 0x2000; // KILL_ON_JOB_CLOSE
                    if (!SetInformationJobObject(handle, 9, ref info, (uint)Marshal.SizeOf(typeof(EXT))))
                        App.Log("Aviso: job object não configurado (erro " + Marshal.GetLastWin32Error() + ").");
                }
                if (!AssignProcessToJobObject(handle, p.Handle))
                    App.Log("Aviso: navegador fora do job object (erro " + Marshal.GetLastWin32Error() + "); será fechado manualmente.");
            }
            catch (Exception e) { App.Log("Aviso: job object: " + e.Message); }
        }
    }

    // ───────────────────────── Chrome DevTools Protocol (mínimo) ─────────────────────────
    class Cdp : IDisposable
    {
        readonly ClientWebSocket ws = new ClientWebSocket();
        readonly Dictionary<int, TaskCompletionSource<object>> pending = new Dictionary<int, TaskCompletionSource<object>>();
        readonly object lk = new object();
        readonly SemaphoreSlim sendLock = new SemaphoreSlim(1, 1);
        int nextId;
        public volatile bool Closed;

        public static Cdp Connect(string url)
        {
            var c = new Cdp();
            if (!c.ws.ConnectAsync(new Uri(url), CancellationToken.None).Wait(10000)) throw new Exception("timeout conectando no navegador");
            Task.Run(() => c.RecvLoop());
            return c;
        }

        async Task RecvLoop()
        {
            var buf = new byte[1 << 16];
            var ms = new MemoryStream();
            try
            {
                while (ws.State == WebSocketState.Open)
                {
                    var r = await ws.ReceiveAsync(new ArraySegment<byte>(buf), CancellationToken.None);
                    if (r.MessageType == WebSocketMessageType.Close) break;
                    ms.Write(buf, 0, r.Count);
                    if (!r.EndOfMessage) continue;
                    var s = Encoding.UTF8.GetString(ms.ToArray());
                    ms.SetLength(0);
                    var m = Json.Parse(s) as Dictionary<string, object>;
                    if (m == null || !m.ContainsKey("id")) continue;
                    int id = Convert.ToInt32(m["id"]);
                    TaskCompletionSource<object> t = null;
                    lock (lk) { if (pending.TryGetValue(id, out t)) pending.Remove(id); }
                    if (t == null) continue;
                    if (m.ContainsKey("error")) t.TrySetException(new Exception(Json.Str(m, "error", "message") ?? "erro CDP"));
                    else t.TrySetResult(m.ContainsKey("result") ? m["result"] : null);
                }
            }
            catch { }
            Closed = true;
            lock (lk)
            {
                foreach (var t in pending.Values) t.TrySetException(new Exception("navegador fechou"));
                pending.Clear();
            }
        }

        public object Send(string method, object prms = null, string session = null, int timeoutMs = 30000)
        {
            if (Closed) throw new Exception("navegador fechou");
            var tcs = new TaskCompletionSource<object>();
            int id;
            lock (lk) { id = ++nextId; pending[id] = tcs; }
            var msg = new Dictionary<string, object> { { "id", id }, { "method", method }, { "params", prms ?? new Dictionary<string, object>() } };
            if (session != null) msg["sessionId"] = session;
            var bytes = Encoding.UTF8.GetBytes(Json.Ser(msg));
            try
            {
                sendLock.Wait();
                try
                {
                    // se o envio travar, a conexão fica inutilizável: derruba para o motor relançar o navegador
                    if (!ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None).Wait(10000))
                    { Dispose(); throw new Exception("timeout enviando " + method); }
                }
                finally { sendLock.Release(); }
                if (!tcs.Task.Wait(timeoutMs)) throw new Exception("timeout em " + method);
                return tcs.Task.Result;
            }
            catch (AggregateException ae) { throw ae.InnerException; }
            finally { lock (lk) pending.Remove(id); }
        }

        public void Dispose() { try { ws.Abort(); ws.Dispose(); } catch { } Closed = true; }
    }

    class Browser : IDisposable
    {
        public Process Proc;
        public Cdp Cdp;

        static string FindExe(string custom)
        {
            var pf = Environment.GetEnvironmentVariable("ProgramFiles");
            var pf86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)");
            var la = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            var c = new[] {
                custom,
                pf + @"\Google\Chrome\Application\chrome.exe",
                pf86 + @"\Google\Chrome\Application\chrome.exe",
                la + @"\Google\Chrome\Application\chrome.exe",
                pf86 + @"\Microsoft\Edge\Application\msedge.exe",
                pf + @"\Microsoft\Edge\Application\msedge.exe"
            };
            if (!string.IsNullOrEmpty(custom))
            {
                // só aceita um executável de navegador Chromium conhecido
                var name = Path.GetFileName(custom).ToLowerInvariant();
                if (name != "chrome.exe" && name != "msedge.exe" && name != "brave.exe")
                    throw new Exception("\"navegador\" no config.json deve apontar para chrome.exe, msedge.exe ou brave.exe.");
            }
            foreach (var p in c) if (!string.IsNullOrEmpty(p) && File.Exists(p)) return p;
            throw new Exception("Chrome ou Edge não encontrado. Defina \"navegador\" no config.json.");
        }

        public static Browser Launch(bool headless, string url, string customExe)
        {
            Directory.CreateDirectory(App.Profile);
            var portFile = Path.Combine(App.Profile, "DevToolsActivePort");
            try { File.Delete(portFile); } catch { }

            var args = new List<string> {
                "--user-data-dir=\"" + App.Profile + "\"",
                "--remote-debugging-port=0",
                "--no-first-run", "--no-default-browser-check",
                "--disable-extensions", "--disable-sync", "--disable-component-update",
                "--disable-background-networking", "--disable-default-apps",
                "--disable-features=Translate,MediaRouter,OptimizationHints,AutofillServerCommunication",
                "--mute-audio", "--autoplay-policy=no-user-gesture-required",
                "--disable-renderer-backgrounding", "--disable-background-timer-throttling",
                "--disable-backgrounding-occluded-windows"
            };
            if (headless) { args.Add("--headless=new"); args.Add("--window-size=640,360"); args.Add("--blink-settings=imagesEnabled=false"); args.Add("about:blank"); }
            else { args.Add("--app=" + url); args.Add("--window-size=520,760"); }

            var psi = new ProcessStartInfo(FindExe(customExe), string.Join(" ", args)) { UseShellExecute = false, CreateNoWindow = true };
            var b = new Browser { Proc = Process.Start(psi) };
            Job.Add(b.Proc);
            try
            {
                var sw = Stopwatch.StartNew();
                while (!File.Exists(portFile))
                {
                    if (b.Proc.HasExited) throw new Exception("o navegador fechou ao iniciar (perfil em uso?)");
                    if (sw.ElapsedMilliseconds > 20000) throw new Exception("navegador não respondeu");
                    Thread.Sleep(150);
                }
                string[] lines = null;
                for (int i = 0; i < 20; i++)
                {
                    try { lines = File.ReadAllLines(portFile); if (lines.Length >= 2) break; } catch { }
                    Thread.Sleep(100);
                }
                if (lines == null || lines.Length < 2) throw new Exception("não foi possível ler a porta do navegador");
                b.Cdp = Cdp.Connect("ws://127.0.0.1:" + lines[0].Trim() + lines[1].Trim());
                return b;
            }
            catch
            {
                // nunca deixa um Chrome órfão segurando o perfil
                if (b.Cdp != null) b.Cdp.Dispose();
                b.Kill();
                try { b.Proc.WaitForExit(3000); } catch { }
                b.Proc.Dispose();
                throw;
            }
        }

        public string[] GetAuth()
        {
            var r = Cdp.Send("Storage.getCookies");
            string token = null, login = null;
            foreach (var c in Json.Arr(r, "cookies"))
            {
                var dom = Json.Str(c, "domain") ?? "";
                if (!dom.EndsWith("twitch.tv")) continue;
                var n = Json.Str(c, "name");
                if (n == "auth-token") token = Json.Str(c, "value");
                if (n == "login") login = Json.Str(c, "value");
            }
            return string.IsNullOrEmpty(token) ? null : new[] { token, login ?? "?" };
        }

        void Kill() { try { if (!Proc.HasExited) Proc.Kill(); } catch { } }

        public void Dispose()
        {
            if (Cdp != null) { try { Cdp.Send("Browser.close", null, null, 3000); } catch { } Cdp.Dispose(); }
            try { if (!Proc.WaitForExit(4000)) Kill(); } catch { }
            try { Proc.Dispose(); } catch { }
        }
    }

    // ───────────────────────── Twitch (consultas públicas) ─────────────────────────
    class Partner
    {
        public string Login, Nome, Game, Title;
        public int Viewers;
        public bool Live, Tibia;
    }

    static class Twitch
    {
        const string GQL = "https://gql.twitch.tv/gql";
        const string CID = "kimne78kx3ncx6brgo4mv6wki5h1ko"; // client público do site twitch.tv
        const string FIELDS = "login displayName stream { type viewersCount } broadcastSettings { title game { name } }";

        static object Query(string query, object vars)
        {
            var req = (HttpWebRequest)WebRequest.Create(GQL);
            req.Method = "POST";
            req.Timeout = 15000;
            req.ReadWriteTimeout = 15000;
            req.ContentType = "application/json";
            req.Headers.Add("Client-ID", CID);
            var body = Encoding.UTF8.GetBytes(Json.Ser(new Dictionary<string, object> { { "query", query }, { "variables", vars } }));
            req.ContentLength = body.Length;
            using (var s = req.GetRequestStream()) s.Write(body, 0, body.Length);
            using (var r = req.GetResponse())
            using (var sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                return Json.Get(Json.Parse(sr.ReadToEnd()), "data");
        }

        static Partner ToPartner(object n)
        {
            var login = Json.Str(n, "login");
            if (login == null) return null;
            var game = Json.Str(n, "broadcastSettings", "game", "name") ?? "";
            var title = Json.Str(n, "broadcastSettings", "title") ?? "";
            int v; int.TryParse(Json.Str(n, "stream", "viewersCount"), out v);
            return new Partner
            {
                Login = login.ToLowerInvariant(),
                Nome = Json.Str(n, "displayName") ?? login,
                Live = Json.Str(n, "stream", "type") == "live",
                Viewers = v, Game = game, Title = title,
                Tibia = game.IndexOf("tibia", StringComparison.OrdinalIgnoreCase) >= 0 || title.IndexOf("rubin", StringComparison.OrdinalIgnoreCase) >= 0
            };
        }

        public static List<Partner> FetchLive(Config cfg)
        {
            var all = new Dictionary<string, Partner>();
            if (!string.IsNullOrEmpty(cfg.Team))
            {
                try
                {
                    var d = Query("query($n:String!){team(name:$n){members(first:100){edges{node{" + FIELDS + "}}}}}", new Dictionary<string, object> { { "n", cfg.Team } });
                    foreach (var e in Json.Arr(d, "team", "members", "edges"))
                    {
                        var p = ToPartner(Json.Get(e, "node"));
                        if (p != null) all[p.Login] = p;
                    }
                }
                catch (WebException) { throw; } // queda de rede: tratada pelo motor
                catch (Exception e) { App.Log("Aviso (team): " + e.Message); }
            }
            var logins = cfg.Canais.Concat(cfg.Favoritos).Distinct().Where(l => !all.ContainsKey(l)).ToList();
            for (int i = 0; i < logins.Count; i += 50)
            {
                var chunk = logins.Skip(i).Take(50).ToArray();
                var d = Query("query($l:[String!]){users(logins:$l){" + FIELDS + "}}", new Dictionary<string, object> { { "l", chunk } });
                foreach (var u in Json.Arr(d, "users"))
                {
                    var p = ToPartner(u);
                    if (p != null) all[p.Login] = p;
                }
            }
            return all.Values
                .Where(p => p.Live && (!cfg.SoTibia || p.Tibia) && !cfg.Ignorar.Contains(p.Login))
                .OrderByDescending(p => p.Viewers).ToList();
        }
    }

    // ───────────────────────── Motor ─────────────────────────
    class Engine
    {
        const string PAGE_SETUP = @"
try {
  localStorage.setItem('video-quality', JSON.stringify({ default: '160p30' }));
  localStorage.setItem('mature', 'true');
  localStorage.setItem('video-muted', JSON.stringify({ default: true }));
} catch (e) {}
try {
  Object.defineProperty(document, 'hidden', { get: function () { return false; } });
  Object.defineProperty(document, 'visibilityState', { get: function () { return 'visible'; } });
} catch (e) {}";

        const string PAGE_TICK = @"(function () {
  var q = function (s) { return document.querySelector(s); };
  var m = q('button[data-a-target=""player-overlay-mature-accept""]') || q('button[data-a-target=""content-classification-gate-overlay-start-watching-button""]');
  if (m) m.click();
  var bonus = false;
  var ic = q('.claimable-bonus__icon');
  var b = (ic && ic.closest('button')) || q('button[aria-label*=""Claim Bonus""]') || q('button[aria-label*=""Resgatar bônus""]');
  if (b) { b.click(); bonus = true; }
  var v = q('video');
  if (v && v.paused) { try { v.play(); } catch (e) {} }
  var bal = q('[data-test-selector=""balance-string""]');
  return JSON.stringify({ t: v ? v.currentTime : -1, bonus: bonus, saldo: bal ? bal.textContent : '', path: location.pathname });
})()";

        public readonly object L = new object();
        public string Account, LastError, Saldo = "";
        public Partner Current;
        public List<Partner> Lives = new List<Partner>();
        public DateTime WatchStart, LastCheck;
        public double VideoT = -1;
        public bool VideoOk, Paused, NeedLogin, LoggingIn;
        public int Bonus;
        public string Forced;

        Browser br;
        string session;
        int stalls;
        readonly ConcurrentQueue<Action> queue = new ConcurrentQueue<Action>();
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        volatile bool stop;
        Thread th;
        Config cfg = new Config();

        public void Start() { th = new Thread(Run) { IsBackground = true }; th.Start(); }
        public void Enqueue(Action a) { queue.Enqueue(a); wake.Set(); }
        public void WakeNow() { wake.Set(); }
        public void Stop()
        {
            stop = true; wake.Set();
            // só mexe no navegador se a thread do motor terminou; senão o job object mata o Chrome quando o app sair
            if (th == null || th.Join(8000)) CloseBrowser();
        }

        void Run()
        {
            App.Log("LiveStore iniciado.");
            while (!stop)
            {
                Action a;
                while (queue.TryDequeue(out a))
                {
                    try { a(); } catch (Exception e) { App.Log("Aviso: " + e.Message); }
                }
                if (stop) break;
                try { Tick(); lock (L) LastError = null; errors = 0; }
                catch (Exception e)
                {
                    errors++;
                    App.Log("Aviso: " + e.Message);
                    lock (L) LastError = e.Message;
                    // navegador morreu, ou aba travada/crashada por 3 ciclos seguidos: relança do zero
                    if (br != null && (br.Cdp == null || br.Cdp.Closed || errors >= 3))
                    {
                        if (errors >= 3) App.Log("Muitas falhas seguidas, reiniciando o navegador.");
                        CloseBrowser();
                        errors = 0;
                    }
                }
                // com erro (ex.: internet caiu), tenta de novo mais rápido
                wake.WaitOne(TimeSpan.FromSeconds(errors > 0 || netDown ? 20 : cfg.ChecarSeg));
            }
        }
        int errors;
        bool netDown;

        void CloseBrowser()
        {
            if (br != null) { try { br.Dispose(); } catch { } br = null; }
            lock (L) { Current = null; VideoT = -1; VideoOk = false; }
        }

        object Page(string method, object prms = null) { return br.Cdp.Send(method, prms, session); }

        void EnsureBrowser()
        {
            if (br != null && !br.Cdp.Closed) return;
            CloseBrowser();
            br = Browser.Launch(true, null, cfg.Navegador);
            try { SetupBrowser(); }
            catch { CloseBrowser(); throw; } // nunca fica com navegador "meio pronto"
        }

        void SetupBrowser()
        {
            var auth = br.GetAuth();
            if (auth == null)
            {
                CloseBrowser();
                lock (L) NeedLogin = true;
                App.Log("Não conectado na Twitch. Clique em \"Entrar na Twitch\".");
                return;
            }
            lock (L) { NeedLogin = false; Account = auth[1]; }
            App.Log("Navegador headless iniciado. Conta: " + auth[1]);

            string targetId = null;
            foreach (var t in Json.Arr(br.Cdp.Send("Target.getTargets"), "targetInfos"))
                if (Json.Str(t, "type") == "page") { targetId = Json.Str(t, "targetId"); break; }
            if (targetId == null) targetId = Json.Str(br.Cdp.Send("Target.createTarget", new { url = "about:blank" }), "targetId");
            session = Json.Str(br.Cdp.Send("Target.attachToTarget", new { targetId = targetId, flatten = true }), "sessionId");

            var ua = Json.Str(br.Cdp.Send("Browser.getVersion"), "userAgent") ?? "";
            Page("Network.setUserAgentOverride", new { userAgent = ua.Replace("HeadlessChrome", "Chrome") });
            Page("Page.enable");
            Page("Page.addScriptToEvaluateOnNewDocument", new { source = PAGE_SETUP });
        }

        void Go(Partner p)
        {
            Page("Page.navigate", new { url = p == null ? "about:blank" : "https://www.twitch.tv/" + p.Login });
            lock (L) { Current = p; WatchStart = DateTime.Now; VideoT = -1; VideoOk = false; Saldo = ""; }
            stalls = 0;
        }

        Partner Choose(List<Partner> lives, string atual, string forced)
        {
            if (lives.Count == 0) return null;
            if (forced != null) { var f = lives.FirstOrDefault(x => x.Login == forced); if (f != null) return f; }
            foreach (var fav in cfg.Favoritos) { var f = lives.FirstOrDefault(x => x.Login == fav); if (f != null) return f; }
            var cur = lives.FirstOrDefault(x => x.Login == atual);
            if (cur != null) return cur; // estabilidade: não fica pulando de live
            return lives[0];
        }

        void Tick()
        {
            cfg = Config.Load();
            bool paused, needLogin; string forced; Partner cur;
            lock (L) { paused = Paused; needLogin = NeedLogin; forced = Forced; cur = Current; }

            if (paused) { if (br != null) { CloseBrowser(); App.Log("Pausado. Navegador fechado."); } return; }
            if (needLogin) return;

            EnsureBrowser();
            if (br == null) return;

            // sessão ainda válida? (a Twitch pode deslogar a conta a qualquer momento)
            var auth = br.GetAuth();
            if (auth == null)
            {
                App.Log("A sessão da Twitch expirou. Clique em \"Entrar na Twitch\" de novo.");
                CloseBrowser();
                lock (L) NeedLogin = true;
                return;
            }

            List<Partner> lives;
            try { lives = Twitch.FetchLive(cfg); }
            catch (WebException e)
            {
                if (!netDown) App.Log("Sem conexão com a Twitch (" + e.Message + "). Tentando de novo a cada 20 s...");
                netDown = true;
                lock (L) LastError = "sem conexão com a Twitch";
                return;
            }
            bool recovered = netDown;
            if (netDown) { netDown = false; App.Log("Conexão com a Twitch restabelecida."); }
            lock (L) { Lives = lives; LastCheck = DateTime.Now; }

            var alvo = Choose(lives, cur == null ? null : cur.Login, forced);
            if (alvo == null)
            {
                if (cur != null) { App.Log("Nenhum parceiro ao vivo. Aguardando (aba em branco)."); Go(null); }
                return;
            }
            if (cur == null || alvo.Login != cur.Login)
            {
                App.Log("Assistindo " + alvo.Nome + " (" + alvo.Viewers + " viewers) - " + Cut(alvo.Title, 70));
                Go(alvo);
                return;
            }
            lock (L) { Current.Viewers = alvo.Viewers; Current.Title = alvo.Title; Current.Game = alvo.Game; }
            if (recovered) { App.Log("Recarregando a live após a queda de conexão."); Go(alvo); return; }

            var res = Page("Runtime.evaluate", new { expression = PAGE_TICK, returnByValue = true });
            var st = Json.Parse(Json.Str(res, "result", "value") ?? "{}");
            double t; double.TryParse(Json.Str(st, "t"), NumberStyles.Float, CultureInfo.InvariantCulture, out t);
            bool bonus = Json.Get(st, "bonus") is bool && (bool)Json.Get(st, "bonus");
            // raid / redirecionamento: a Twitch levou a aba para outro canal
            var pathNow = (Json.Str(st, "path") ?? "").Trim('/').ToLowerInvariant();
            if (pathNow != alvo.Login)
            {
                App.Log("A aba saiu de " + alvo.Nome + " (foi para /" + pathNow + ", provavelmente raid). Voltando para um parceiro.");
                lock (L) Current = null; // força nova escolha no próximo ciclo
                WakeNow();
                return;
            }
            double lastT; lock (L) lastT = VideoT;
            bool ok = t > 0 && t > lastT;
            stalls = ok ? 0 : stalls + 1;
            lock (L)
            {
                VideoT = t; VideoOk = ok;
                var s = Json.Str(st, "saldo"); if (!string.IsNullOrEmpty(s)) Saldo = s;
                if (bonus) Bonus++;
            }
            if (bonus) App.Log("Bônus de pontos do canal resgatado.");
            if (stalls >= 2) { App.Log("Vídeo parado, recarregando a live."); Go(alvo); }
        }

        // ── ações pedidas pelo painel (rodam na thread do motor) ──
        public void RequestLogin()
        {
            lock (L) { if (LoggingIn) return; LoggingIn = true; } // evita abrir várias janelas de login
            Enqueue(() =>
            {
                try
                {
                    CloseBrowser();
                    App.Log("Abrindo janela da Twitch. Entre na sua conta; ela fecha sozinha quando der certo.");
                    using (var b = Browser.Launch(false, "https://www.twitch.tv/login", cfg.Navegador))
                    {
                        var had = b.GetAuth();
                        if (had != null) App.Log("Já conectado como " + had[1] + ". Pode fechar a janela.");
                        for (int i = 0; i < 900 && !stop && !b.Cdp.Closed; i++)
                        {
                            string[] a = null;
                            try { a = b.GetAuth(); } catch { }
                            if (a != null && had == null) { App.Log("Conectado como " + a[1] + "."); Thread.Sleep(1500); break; }
                            Thread.Sleep(1000);
                        }
                    }
                }
                finally { lock (L) { NeedLogin = false; LoggingIn = false; } }
            });
        }

        public void RequestScreenshot(Action<Image> done)
        {
            Enqueue(() =>
            {
                Image img = null;
                if (br != null && !br.Cdp.Closed)
                {
                    var r = Page("Page.captureScreenshot", new { format = "jpeg", quality = 70 });
                    var data = Json.Str(r, "data");
                    if (data != null) img = Image.FromStream(new MemoryStream(Convert.FromBase64String(data)));
                }
                done(img);
            });
        }

        static string Cut(string s, int n) { s = s ?? ""; return s.Length <= n ? s : s.Substring(0, n) + "…"; }
    }

    // ───────────────────────── Iniciar com o Windows ─────────────────────────
    static class Autostart
    {
        const string KEY = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string NAME = "LiveStore";
        static string Expected { get { return "\"" + Application.ExecutablePath + "\" --tray"; } }
        // só conta como ativo se apontar para ESTE exe (se o exe mudou de pasta, aparece desmarcado)
        public static bool Get()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(KEY))
                return k != null && string.Equals(k.GetValue(NAME) as string, Expected, StringComparison.OrdinalIgnoreCase);
        }
        public static void Set(bool on)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(KEY))
            {
                if (on) k.SetValue(NAME, Expected);
                else k.DeleteValue(NAME, false);
            }
        }
    }

    // ───────────────────────── Painel ─────────────────────────
    class Panel : Form
    {
        readonly Engine eng;
        readonly Label lblConta = new Label(), lblStatus = new Label(), lblVideo = new Label(), lblInfo = new Label();
        readonly Button btnLogin = new Button(), btnPause = new Button(), btnCheck = new Button(), btnPrint = new Button(), btnOpen = new Button();
        readonly Button btnAuto = new Button(), btnCfg = new Button(), btnLog = new Button();
        readonly CheckBox chkStart = new CheckBox();
        readonly ListView lv = new ListView();
        readonly PictureBox pic = new PictureBox();
        readonly TextBox txtLog = new TextBox();
        DateTime lastListUpdate;
        Font boldFont;

        public Panel(Engine e)
        {
            eng = e;
            Text = "LiveStore — RubinOT Live Coins";
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96f, 96f);
            ClientSize = new Size(560, 650);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            Font = new Font("Segoe UI", 9f);
            Icon = TrayApp.MakeIcon(Color.FromArgb(145, 70, 255));
            StartPosition = FormStartPosition.CenterScreen;

            Place(lblConta, 10, 8, 540, 20); lblConta.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            Place(lblStatus, 10, 30, 540, 20);
            Place(lblVideo, 10, 50, 540, 20);
            Place(lblInfo, 10, 70, 540, 20);

            Btn(btnLogin, "Entrar na Twitch", 10, 96, 125, (s, a) => eng.RequestLogin());
            Btn(btnPause, "Pausar", 140, 96, 90, (s, a) => { lock (eng.L) eng.Paused = !eng.Paused; eng.WakeNow(); });
            Btn(btnCheck, "Verificar agora", 235, 96, 110, (s, a) => eng.WakeNow());
            Btn(btnPrint, "Print da aba", 350, 96, 95, (s, a) => TakePrint());
            Btn(btnOpen, "Abrir no navegador", 450, 96, 100, (s, a) =>
            {
                string l = null; lock (eng.L) if (eng.Current != null) l = eng.Current.Login;
                if (l != null) Process.Start("https://www.twitch.tv/" + l);
            });

            var lblL = new Label { Text = "Parceiros ao vivo agora (duplo clique = fixar este canal)" };
            Place(lblL, 10, 134, 540, 18);
            lv.View = View.Details; lv.FullRowSelect = true; lv.MultiSelect = false; lv.HideSelection = false;
            lv.Columns.Add("Canal", 140); lv.Columns.Add("Viewers", 60); lv.Columns.Add("Título", 315);
            Place(lv, 10, 154, 540, 160);
            lv.DoubleClick += (s, a) =>
            {
                if (lv.SelectedItems.Count == 0) return;
                var login = (string)lv.SelectedItems[0].Tag;
                lock (eng.L) eng.Forced = login;
                App.Log("Canal fixado manualmente: " + login);
                eng.WakeNow();
            };

            Btn(btnAuto, "Voltar ao automático", 10, 320, 150, (s, a) => { lock (eng.L) eng.Forced = null; App.Log("Modo automático."); eng.WakeNow(); });
            chkStart.Text = "Iniciar com o Windows"; Place(chkStart, 172, 323, 170, 22);
            chkStart.Checked = Autostart.Get();
            chkStart.CheckedChanged += (s, a) => Autostart.Set(chkStart.Checked);
            Btn(btnCfg, "Config", 380, 320, 80, (s, a) => Process.Start(Path.Combine(Environment.SystemDirectory, "notepad.exe"), "\"" + App.ConfigFile + "\""));
            Btn(btnLog, "Pasta", 470, 320, 80, (s, a) => Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "\"" + App.Data + "\""));

            pic.SizeMode = PictureBoxSizeMode.Zoom; pic.BorderStyle = BorderStyle.FixedSingle; pic.BackColor = Color.Black;
            Place(pic, 10, 356, 300, 169);
            var hint = new Label { Text = "\"Print da aba\" mostra o que o navegador invisível está exibindo agora. Se aparecer a live tocando, está tudo certo.", ForeColor = Color.DimGray };
            Place(hint, 320, 356, 230, 80);

            txtLog.Multiline = true; txtLog.ReadOnly = true; txtLog.ScrollBars = ScrollBars.Vertical; txtLog.BackColor = Color.White;
            txtLog.Font = new Font("Consolas", 8.5f);
            Place(txtLog, 10, 532, 540, 110);

            foreach (var l in File.Exists(App.LogFile) ? File.ReadAllLines(App.LogFile).Reverse().Take(60).Reverse() : new string[0])
                txtLog.AppendText(l + Environment.NewLine);

            FormClosing += (s, a) => { if (a.CloseReason == CloseReason.UserClosing) { a.Cancel = true; Hide(); } };
        }

        void Place(Control c, int x, int y, int w, int h) { c.SetBounds(x, y, w, h); Controls.Add(c); }
        void Btn(Button b, string t, int x, int y, int w, EventHandler h) { b.Text = t; Place(b, x, y, w, 28); b.Click += h; }

        void TakePrint()
        {
            btnPrint.Enabled = false;
            eng.RequestScreenshot(img => BeginInvoke(new Action(() =>
            {
                btnPrint.Enabled = true;
                if (img == null) { App.Log("Sem aba aberta para tirar print."); return; }
                var old = pic.Image; pic.Image = img; if (old != null) old.Dispose();
            })));
        }

        public void AppendLog(string line)
        {
            if (txtLog.Lines.Length > 400) txtLog.Lines = txtLog.Lines.Skip(200).ToArray();
            txtLog.AppendText(line + Environment.NewLine);
        }

        public void UpdateView(TrayApp.Snap s)
        {
            lblConta.Text = "Conta Twitch: " + (s.NeedLogin ? "não conectada" : (s.Account ?? "verificando..."));
            lblStatus.Text = "Status: " + s.StatusText;
            lblStatus.ForeColor = s.Color;
            lblVideo.Text = s.VideoText;
            lblInfo.Text = "Bônus resgatados: " + s.Bonus + (string.IsNullOrEmpty(s.Saldo) ? "" : "   |   Pontos no canal: " + s.Saldo)
                         + "   |   Última checagem: " + (s.LastCheck == DateTime.MinValue ? "-" : s.LastCheck.ToString("HH:mm:ss"))
                         + (s.Forced != null ? "   |   FIXADO: " + s.Forced : "");
            btnPause.Text = s.Paused ? "Retomar" : "Pausar";
            btnLogin.Enabled = !s.LoggingIn;
            btnOpen.Enabled = btnPrint.Enabled = s.Current != null;
            if (chkStart.Checked != Autostart.Get()) chkStart.Checked = Autostart.Get();

            if (s.LastCheck != lastListUpdate)
            {
                lastListUpdate = s.LastCheck;
                lv.BeginUpdate();
                lv.Items.Clear();
                foreach (var p in s.Lives)
                {
                    var it = new ListViewItem(new[] { p.Nome, p.Viewers.ToString(), p.Title }) { Tag = p.Login };
                    if (s.Current != null && p.Login == s.Current.Login) it.Font = boldFont ?? (boldFont = new Font(lv.Font, FontStyle.Bold));
                    lv.Items.Add(it);
                }
                lv.EndUpdate();
            }
        }
    }

    // ───────────────────────── Bandeja ─────────────────────────
    class TrayApp : ApplicationContext
    {
        public class Snap
        {
            public string Account, StatusText, VideoText, Saldo, Forced;
            public Partner Current;
            public List<Partner> Lives;
            public DateTime LastCheck;
            public int Bonus;
            public bool Paused, NeedLogin, LoggingIn;
            public Color Color;
        }

        readonly Engine eng = new Engine();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ToolStripMenuItem miStatus = new ToolStripMenuItem(), miPause = new ToolStripMenuItem("Pausar"), miStart = new ToolStripMenuItem("Iniciar com o Windows");
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 1000 };
        readonly Dictionary<Color, Icon> icons = new Dictionary<Color, Icon>();
        Panel panel;
        bool warnedLogin;

        public TrayApp(bool startHidden, bool firstRun)
        {
            if (firstRun)
            {
                var r = MessageBox.Show("Quer que o LiveStore inicie junto com o Windows?\n\nVocê pode mudar isso depois no painel.",
                    "LiveStore", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                Autostart.Set(r == DialogResult.Yes);
                App.Log("Iniciar com o Windows: " + (r == DialogResult.Yes ? "ativado" : "desativado") + ".");
            }

            miStatus.Enabled = false;
            var menu = new ContextMenuStrip();
            menu.Items.Add(miStatus);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Abrir painel", null, (s, a) => ShowPanel());
            menu.Items.Add("Entrar na Twitch", null, (s, a) => eng.RequestLogin());
            menu.Items.Add(miPause);
            miPause.Click += (s, a) => { lock (eng.L) eng.Paused = !eng.Paused; eng.WakeNow(); };
            menu.Items.Add(miStart);
            miStart.Click += (s, a) => Autostart.Set(!Autostart.Get());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Sair", null, (s, a) => Quit());
            menu.Opening += (s, a) => { miStart.Checked = Autostart.Get(); };

            tray.ContextMenuStrip = menu;
            tray.Icon = Ico(Color.Gray);
            tray.Text = "LiveStore";
            tray.Visible = true;
            tray.DoubleClick += (s, a) => ShowPanel();

            panel = new Panel(eng);
            eng.Start();
            timer.Tick += (s, a) => Update();
            timer.Start();
            if (!startHidden) ShowPanel();
        }

        void ShowPanel()
        {
            panel.Show();
            if (panel.WindowState == FormWindowState.Minimized) panel.WindowState = FormWindowState.Normal;
            panel.Activate();
        }

        void Quit()
        {
            timer.Stop();
            tray.Visible = false;
            App.Log("Encerrando.");
            eng.Stop();
            ExitThread();
        }

        Snap Take()
        {
            var s = new Snap();
            lock (eng.L)
            {
                s.Account = eng.Account; s.Current = eng.Current; s.Lives = eng.Lives.ToList(); s.LastCheck = eng.LastCheck;
                s.Bonus = eng.Bonus; s.Paused = eng.Paused; s.NeedLogin = eng.NeedLogin; s.LoggingIn = eng.LoggingIn;
                s.Saldo = eng.Saldo; s.Forced = eng.Forced;
                var cur = eng.Current;
                if (s.LoggingIn) { s.StatusText = "aguardando você entrar na janela da Twitch"; s.Color = Color.DarkOrange; }
                else if (s.NeedLogin) { s.StatusText = "não conectado — clique em Entrar na Twitch"; s.Color = Color.Firebrick; }
                else if (s.Paused) { s.StatusText = "pausado"; s.Color = Color.Gray; }
                else if (cur != null)
                {
                    var min = (int)(DateTime.Now - eng.WatchStart).TotalMinutes;
                    s.StatusText = "assistindo " + cur.Nome + " há " + min + " min (" + cur.Viewers + " viewers, " + cur.Game + ")";
                    s.Color = eng.VideoOk || eng.VideoT < 0 ? Color.ForestGreen : Color.DarkOrange;
                }
                else if (eng.LastError != null) { s.StatusText = "erro: " + eng.LastError; s.Color = Color.Firebrick; }
                else if (eng.LastCheck == DateTime.MinValue) { s.StatusText = "iniciando..."; s.Color = Color.Gray; }
                else { s.StatusText = "nenhum parceiro ao vivo em Tibia agora — aguardando"; s.Color = Color.Goldenrod; }

                if (cur == null) s.VideoText = "Vídeo: -";
                else if (eng.VideoT < 0) s.VideoText = "Vídeo: carregando (confere no próximo ciclo)";
                else if (eng.VideoOk) s.VideoText = "Vídeo: rodando OK (posição " + (int)eng.VideoT + "s)";
                else s.VideoText = "Vídeo: parado — vai recarregar sozinho";
            }
            return s;
        }

        void Update()
        {
            string line;
            while (App.UiLog.TryDequeue(out line)) panel.AppendLog(line);
            var s = Take();
            miStatus.Text = s.StatusText.Length > 60 ? s.StatusText.Substring(0, 60) + "…" : s.StatusText;
            miPause.Text = s.Paused ? "Retomar" : "Pausar";
            var tip = "LiveStore: " + s.StatusText;
            tray.Text = tip.Length > 63 ? tip.Substring(0, 62) + "…" : tip;
            tray.Icon = Ico(s.Color);
            if (panel.Visible) panel.UpdateView(s);
            if (s.NeedLogin && !warnedLogin)
            {
                warnedLogin = true;
                tray.ShowBalloonTip(8000, "LiveStore", "Conecte sua conta da Twitch: clique com o botão direito no ícone > Entrar na Twitch.", ToolTipIcon.Info);
            }
            if (!s.NeedLogin) warnedLogin = false;
        }

        Icon Ico(Color c)
        {
            Icon i;
            if (!icons.TryGetValue(c, out i)) { i = MakeIcon(c); icons[c] = i; }
            return i;
        }

        public static Icon MakeIcon(Color c)
        {
            using (var bmp = new Bitmap(32, 32))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    using (var br = new SolidBrush(c)) g.FillEllipse(br, 1, 1, 30, 30);
                    using (var f = new Font("Segoe UI", 15f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString("L", f, Brushes.White, new RectangleF(0, 1, 32, 32), sf);
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }
    }

    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main(string[] args)
        {
            bool created;
            using (var mtx = new Mutex(true, @"Local\LiveStore_SingleInstance", out created))
            {
                if (!created) { MessageBox.Show("O LiveStore já está rodando (ícone perto do relógio).", "LiveStore"); return; }
                var marker = Path.Combine(App.Data, ".iniciado");
                Directory.CreateDirectory(App.Data);
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                if (args.Contains("--teste"))
                {
                    // diagnóstico: lista quem está ao vivo e testa o navegador headless, grava no log e sai
                    try
                    {
                        var lives = Twitch.FetchLive(Config.Load());
                        App.Log("TESTE: " + lives.Count + " parceiro(s) ao vivo: " + string.Join(", ", lives.Select(p => p.Login + "(" + p.Viewers + ")")));
                        using (var b = Browser.Launch(true, null, ""))
                        {
                            var a = b.GetAuth();
                            App.Log("TESTE: navegador OK, login = " + (a == null ? "não conectado" : a[1]));
                        }
                    }
                    catch (Exception e) { App.Log("TESTE falhou: " + e.Message); }
                    return;
                }
                try { SetProcessDPIAware(); } catch { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += (s, e) => App.Log("Erro na interface: " + e.Exception.Message);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => App.Log("Erro fatal: " + e.ExceptionObject);
                bool firstRun = !File.Exists(marker);
                try { File.WriteAllText(marker, DateTime.Now.ToString("o")); } catch { }
                Application.Run(new TrayApp(args.Contains("--tray"), firstRun));
                GC.KeepAlive(mtx);
            }
        }
    }
}
