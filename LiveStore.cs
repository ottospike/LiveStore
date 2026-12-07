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
        // notificações do Windows: { tipo, título, texto } — tipo "login" faz o clique abrir o login
        public static readonly ConcurrentQueue<string[]> Notices = new ConcurrentQueue<string[]>();
        public static void Notify(string kind, string title, string text) { Notices.Enqueue(new[] { kind, title, text }); }

        // abre algo e já libera o handle do processo (não precisamos dele)
        public static void Start(string file, string args = null)
        {
            var p = args == null ? Process.Start(file) : Process.Start(file, args);
            if (p != null) p.Dispose();
        }
        public static void Start(ProcessStartInfo psi) { var p = Process.Start(psi); if (p != null) p.Dispose(); }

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
        // o RubinOT só conta Live Coins em lives com "!rubinot" no título (regra da Live Store)
        public bool ExigirRubinot = true;
        // lives com pelo menos este número de viewers passam na frente de tudo (0 = desligado)
        public int PrioridadeViewers = 4000;
        public int ChecarSeg = 60;
        // Modo leve (padrão): sem navegador, presença no chat + pedidos de vídeo. Confirmado que conta Live Coins.
        public bool ModoLeve = true;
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
            LastLoadFailed = false;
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
                var er = Json.Get(o, "exigirRubinot"); if (er is bool) c.ExigirRubinot = (bool)er;
                int pv; if (int.TryParse(Json.Str(o, "prioridadeViewers"), out pv)) c.PrioridadeViewers = Math.Max(0, pv);
                int n; if (int.TryParse(Json.Str(o, "checarSeg"), out n)) c.ChecarSeg = Math.Min(3600, Math.Max(20, n));
                c.Navegador = Json.Str(o, "navegador") ?? "";
                var ml = Json.Get(o, "modoLeve"); if (ml is bool) c.ModoLeve = (bool)ml;
            }
            catch (Exception e)
            {
                // JSON inválido (ex.: salvando no Notepad): mantém a última config boa em vez de zerar favoritos/ignorar
                App.Log("config.json inválido, usando a última versão válida: " + e.Message);
                LastLoadFailed = true;
                if (lastGood != null) return lastGood;
                c.Canais.AddRange(CanaisPadrao);
            }
            lastGood = c;
            return c;
        }
        static Config lastGood;
        public static bool LastLoadFailed;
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
            sb.Append("  \"exigirRubinot\": " + (ExigirRubinot ? "true" : "false") + ",\n");
            sb.Append("  \"prioridadeViewers\": " + PrioridadeViewers + ",\n");
            sb.Append("  \"checarSeg\": " + ChecarSeg + ",\n");
            sb.Append("  \"navegador\": " + Json.Ser(Navegador) + ",\n");
            sb.Append("  \"modoLeve\": " + (ModoLeve ? "true" : "false") + ",\n");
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
            try
            {
                if (!c.ws.ConnectAsync(new Uri(url), CancellationToken.None).Wait(10000)) throw new Exception("timeout conectando no navegador");
            }
            catch { c.Dispose(); throw; }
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
                    var s = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                    ms.SetLength(0);
                    if (s.IndexOf("\"id\":", StringComparison.Ordinal) < 0) continue; // evento sem id (Page.* etc.): ignorado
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

        // Janela de login SEM porta de depuração e sem flags estranhas: a Twitch bloqueia login em navegador controlado.
        // Mata qualquer Chrome/Edge que esteja usando o perfil do LiveStore (e só esse perfil).
        // Um navegador travado que não morreu prende a pasta e impede abrir outro ("perfil em uso").
        public static void KillProfileOrphans()
        {
            try
            {
                var prof = App.Profile.TrimEnd('\\').ToLowerInvariant();
                using (var q = new System.Management.ManagementObjectSearcher(
                    "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name='chrome.exe' OR Name='msedge.exe' OR Name='brave.exe'"))
                using (var list = q.Get())
                {
                    foreach (System.Management.ManagementObject o in list)
                    {
                        using (o)
                        {
                            var cl = (o["CommandLine"] as string ?? "").ToLowerInvariant();
                            bool mine = cl.Contains("--user-data-dir=\"" + prof + "\"")
                                     || cl.Contains("--user-data-dir=" + prof + " ")
                                     || cl.EndsWith("--user-data-dir=" + prof);
                            if (!mine) continue;
                            try { using (var p = Process.GetProcessById(Convert.ToInt32(o["ProcessId"]))) { p.Kill(); p.WaitForExit(3000); } } catch { }
                        }
                    }
                }
            }
            catch (Exception e) { App.Log("Aviso: limpeza de navegador antigo: " + e.Message); }
        }

        public static Process LaunchPlain(string url, string customExe)
        {
            KillProfileOrphans();
            Directory.CreateDirectory(App.Profile);
            var args = "--user-data-dir=\"" + App.Profile + "\" --no-first-run --no-default-browser-check --app=" + url + " --window-size=520,760";
            var p = Process.Start(new ProcessStartInfo(FindExe(customExe), args) { UseShellExecute = false });
            Job.Add(p);
            return p;
        }

        public static Browser Launch(bool headless, string url, string customExe)
        {
            Directory.CreateDirectory(App.Profile);
            KillProfileOrphans(); // garante que nenhum navegador antigo segura o perfil
            var portFile = Path.Combine(App.Profile, "DevToolsActivePort");
            try { File.Delete(portFile); } catch { }

            var args = new List<string> {
                "--user-data-dir=\"" + App.Profile + "\"",
                "--remote-debugging-port=0",
                "--no-first-run", "--no-default-browser-check",
                "--disable-extensions", "--disable-sync", "--disable-component-update",
                "--disable-background-networking", "--disable-default-apps",
                "--disable-features=Translate,MediaRouter,OptimizationHints,AutofillServerCommunication,SpareRendererForSitePerProcess,BackForwardCache,CalculateNativeWinOcclusion,HardwareMediaKeyHandling,GlobalMediaControls,Prerender2",
                "--no-pings",
                "--mute-audio", "--autoplay-policy=no-user-gesture-required",
                "--disable-renderer-backgrounding", "--disable-background-timer-throttling",
                "--disable-backgrounding-occluded-windows"
            };
            if (headless)
            {
                args.Add("--headless=new"); args.Add("--window-size=640,360"); args.Add("--blink-settings=imagesEnabled=false");
                // modo leve (medido: ~36% menos memória e ~80% menos CPU, vídeo igual em 160p).
                // Sem placa de vídeo o Chrome invisível não simula a GPU na CPU; o vídeo em 160p decodifica fácil.
                args.Add("--disable-gpu"); args.Add("--disable-software-rasterizer");
                args.Add("--renderer-process-limit=2");
                args.Add("about:blank");
            }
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
            var r = Cdp.Send("Storage.getCookies", null, null, 10000);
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
            KillProfileOrphans(); // processos filhos ou travados que sobraram
        }
    }

    // ───────────────────────── Twitch (consultas públicas) ─────────────────────────
    class Partner
    {
        public string Login, Nome, Game, Title;
        public int Viewers;
        public bool Live, Tibia, TagRubinot;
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
            try
            {
                using (var s = req.GetRequestStream()) s.Write(body, 0, body.Length);
                using (var r = req.GetResponse())
                using (var sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                    return Json.Get(Json.Parse(sr.ReadToEnd()), "data");
            }
            catch (WebException e) { if (e.Response != null) e.Response.Close(); throw; }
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
                Tibia = game.IndexOf("tibia", StringComparison.OrdinalIgnoreCase) >= 0 || title.IndexOf("rubin", StringComparison.OrdinalIgnoreCase) >= 0,
                TagRubinot = title.IndexOf("!rubinot", StringComparison.OrdinalIgnoreCase) >= 0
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
                .Where(p => p.Live && (!cfg.SoTibia || p.Tibia) && (!cfg.ExigirRubinot || p.TagRubinot) && !cfg.Ignorar.Contains(p.Login))
                .OrderByDescending(p => p.Viewers).ToList();
        }
    }

    // ───────────────────────── Modo leve (EXPERIMENTAL): sem navegador ─────────────────────────
    // Faz o que o site faz para contar a pessoa como espectadora, sem abrir player:
    //  1) fica conectado no chat do canal com a conta (aparece na lista de quem está no chat);
    //  2) a cada 20 s pede o acesso à live e busca só o cabeçalho (HEAD) de um pedaço do vídeo em 160p.
    // Não resgata bônus de pontos (isso exige o navegador).
    class LightWatcher : IDisposable
    {
        const string CID = "kimne78kx3ncx6brgo4mv6wki5h1ko";
        readonly string token, login;
        readonly object lk = new object();
        readonly Random rnd = new Random();
        string channel, okChannel;
        DateTime lastOk = DateTime.MinValue;
        int seconds;
        volatile bool stop;
        volatile ClientWebSocket ws;
        public volatile bool AuthFailed, ChatJoined;
        readonly Thread hls, chat;

        public LightWatcher(string token, string login)
        {
            this.token = token; this.login = login.ToLowerInvariant();
            hls = new Thread(HlsLoop) { IsBackground = true }; hls.Start();
            chat = new Thread(ChatLoop) { IsBackground = true }; chat.Start();
        }

        public void SetChannel(string c)
        {
            lock (lk) { channel = c == null ? null : c.ToLowerInvariant(); seconds = 0; okChannel = null; }
            ChatJoined = false;
        }

        public int Seconds { get { lock (lk) return seconds; } }
        public bool HealthyFor(string c) { lock (lk) return okChannel == c && (DateTime.Now - lastOk).TotalSeconds < 75; }

        void Sleep(int ms) { for (int i = 0; i < ms / 250 && !stop; i++) Thread.Sleep(250); }

        HttpWebRequest Req(string url, string method)
        {
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.Method = method; r.Timeout = 15000; r.ReadWriteTimeout = 15000;
            r.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36";
            return r;
        }

        string Get(string url)
        {
            var r = Req(url, "GET");
            try
            {
                using (var resp = r.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) return sr.ReadToEnd();
            }
            catch (WebException e) { CloseResp(e); throw; }
        }

        void Head(string url)
        {
            var r = Req(url, "HEAD");
            try { using (r.GetResponse()) { } }
            catch (WebException e) { CloseResp(e); throw; }
        }

        object Gql(string query, object vars)
        {
            var r = Req("https://gql.twitch.tv/gql", "POST");
            r.ContentType = "application/json";
            r.Headers.Add("Client-ID", CID);
            r.Headers.Add("Authorization", "OAuth " + token);
            var body = Encoding.UTF8.GetBytes(Json.Ser(new Dictionary<string, object> { { "query", query }, { "variables", vars } }));
            r.ContentLength = body.Length;
            try
            {
                using (var st = r.GetRequestStream()) st.Write(body, 0, body.Length);
                using (var resp = r.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) return Json.Parse(sr.ReadToEnd());
            }
            catch (WebException e) { Check401(e); throw; }
        }

        static void CloseResp(WebException e)
        {
            var hr = e.Response as HttpWebResponse;
            if (hr != null) hr.Close();
        }

        void Check401(WebException e)
        {
            var hr = e.Response as HttpWebResponse;
            if (hr == null) return;
            if (hr.StatusCode == HttpStatusCode.Unauthorized) AuthFailed = true;
            hr.Close();
        }

        static string Resolve(string baseUrl, string rel)
        {
            if (rel.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return rel;
            return new Uri(new Uri(baseUrl), rel).ToString();
        }

        void HlsLoop()
        {
            string tokChannel = null, variant = null;
            DateTime tokAt = DateTime.MinValue;
            bool failing = false;
            while (!stop)
            {
                string ch; lock (lk) ch = channel;
                if (ch == null) { Sleep(1000); continue; }
                try
                {
                    if (variant == null || ch != tokChannel || (DateTime.Now - tokAt).TotalMinutes >= 10)
                    {
                        var d = Gql("query($login:String!){streamPlaybackAccessToken(channelName:$login,params:{platform:\"web\",playerBackend:\"mediaplayer\",playerType:\"site\"}){value signature}}",
                                    new Dictionary<string, object> { { "login", ch } });
                        var val = Json.Str(d, "data", "streamPlaybackAccessToken", "value");
                        var sig = Json.Str(d, "data", "streamPlaybackAccessToken", "signature");
                        if (val == null || sig == null)
                        {
                            var err = Json.Arr(d, "errors").Select(x => Json.Str(x, "message")).FirstOrDefault();
                            throw new Exception("Twitch não liberou o acesso à live" + (err != null ? " (" + err + ")" : ""));
                        }
                        var master = Get("https://usher.ttvnw.net/api/channel/hls/" + Uri.EscapeDataString(ch) + ".m3u8?allow_source=true&player_backend=mediaplayer&playlist_include_framerate=true&p=" + rnd.Next(1000000, 9999999) +
                                         "&sig=" + Uri.EscapeDataString(sig) + "&token=" + Uri.EscapeDataString(val));
                        // escolhe a qualidade de menor bitrate que tenha vídeo
                        long best = long.MaxValue; string pick = null;
                        var lines = master.Split('\n').Select(l => l.Trim()).ToArray();
                        for (int i = 0; i < lines.Length - 1; i++)
                        {
                            if (!lines[i].StartsWith("#EXT-X-STREAM-INF")) continue;
                            if (lines[i].IndexOf("audio_only", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                            var m = System.Text.RegularExpressions.Regex.Match(lines[i], @"BANDWIDTH=(\d+)");
                            long bw; if (!m.Success || !long.TryParse(m.Groups[1].Value, out bw)) continue;
                            if (bw < best && lines[i + 1].Length > 0 && !lines[i + 1].StartsWith("#")) { best = bw; pick = lines[i + 1]; }
                        }
                        if (pick == null) throw new Exception("lista de qualidades vazia");
                        variant = pick; tokChannel = ch; tokAt = DateTime.Now;
                    }
                    var pl = Get(variant);
                    var seg = pl.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0 && !l.StartsWith("#"));
                    if (seg == null) throw new Exception("lista de vídeo vazia");
                    Head(Resolve(variant, seg));
                    lock (lk)
                    {
                        if (channel == ch)
                        {
                            seconds = okChannel == ch ? seconds + (int)Math.Min(60, Math.Max(1, (DateTime.Now - lastOk).TotalSeconds)) : 1;
                            okChannel = ch; lastOk = DateTime.Now;
                        }
                    }
                    if (failing) { failing = false; App.Log("Modo leve: vídeo voltou a responder."); }
                }
                catch (Exception e)
                {
                    variant = null;
                    if (!failing) { failing = true; App.Log("Modo leve: falha no vídeo (" + e.Message + "). Tentando de novo."); }
                }
                for (int i = 0; i < 80 && !stop; i++)   // 20 s, mas sai antes se trocar de canal
                {
                    string now; lock (lk) now = channel;
                    if (now != ch) break;
                    Thread.Sleep(250);
                }
            }
        }

        void ChatLoop()
        {
            int backoff = 2;
            while (!stop && !AuthFailed)
            {
                try
                {
                    using (var w = new ClientWebSocket())
                    {
                        ws = w;
                        if (!w.ConnectAsync(new Uri("wss://irc-ws.chat.twitch.tv:443"), CancellationToken.None).Wait(15000)) throw new Exception("timeout conectando no chat");
                        Action<string> send = line =>
                        {
                            var b = Encoding.UTF8.GetBytes(line + "\r\n");
                            if (!w.SendAsync(new ArraySegment<byte>(b), WebSocketMessageType.Text, true, CancellationToken.None).Wait(10000)) throw new Exception("timeout enviando ao chat");
                        };
                        send("CAP REQ :twitch.tv/membership");
                        send("PASS oauth:" + token);
                        send("NICK " + login);
                        string joined = null;
                        var buf = new byte[16384];
                        var sb = new StringBuilder();
                        Task<WebSocketReceiveResult> pending = null;
                        var lastMsg = DateTime.Now;
                        while (!stop && w.State == WebSocketState.Open)
                        {
                            string ch; lock (lk) ch = channel;
                            if (ch != joined)
                            {
                                if (joined != null) send("PART #" + joined);
                                if (ch != null) send("JOIN #" + ch);
                                joined = ch; ChatJoined = false;
                            }
                            if (pending == null) pending = w.ReceiveAsync(new ArraySegment<byte>(buf), CancellationToken.None);
                            if (!pending.Wait(1000))
                            {
                                if ((DateTime.Now - lastMsg).TotalMinutes > 7) throw new Exception("chat sem resposta");
                                continue;
                            }
                            var r = pending.Result; pending = null;
                            if (r.MessageType == WebSocketMessageType.Close) break;
                            sb.Append(Encoding.UTF8.GetString(buf, 0, r.Count));
                            if (!r.EndOfMessage) continue;
                            lastMsg = DateTime.Now;
                            foreach (var line in sb.ToString().Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
                            {
                                if (line.StartsWith("PING")) { send("PONG" + line.Substring(4)); continue; }
                                // a Twitch avisa antes de manutenção no servidor de chat: reconecta na hora
                                if (line == ":tmi.twitch.tv RECONNECT" || line.StartsWith(":tmi.twitch.tv RECONNECT ")) { backoff = 1; throw new Exception("a Twitch pediu para reconectar o chat"); }
                                if (line.Contains("Login authentication failed") || line.Contains("Improperly formatted auth"))
                                {
                                    AuthFailed = true; App.Log("Modo leve: a Twitch recusou o login no chat."); return;
                                }
                                if (line.Contains(" 001 ")) { backoff = 2; App.Log("Modo leve: conectado no chat da Twitch."); }
                                if (joined != null && line.StartsWith(":" + login + "!") && line.Contains(" JOIN #" + joined))
                                {
                                    ChatJoined = true; App.Log("Modo leve: presente no chat de #" + joined + ".");
                                }
                            }
                            sb.Clear();
                        }
                    }
                }
                catch (Exception e)
                {
                    var msg = e is AggregateException && e.InnerException != null ? e.InnerException.Message : e.Message;
                    if (!stop) App.Log("Modo leve: chat caiu (" + msg + "). Reconectando em " + backoff + " s.");
                }
                ws = null; ChatJoined = false;
                Sleep(backoff * 1000);
                backoff = Math.Min(60, backoff * 2);
            }
        }

        public void Dispose()
        {
            stop = true;
            var w = ws; if (w != null) { try { w.Abort(); } catch { } }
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
  // modo leve: esconde as mensagens do chat (o chat continua conectado e o botão de bônus continua visível)
  var css = '.chat-scrollable-area__message-container, .chat-line__message, .chat-line__status, .chat-paused-footer,' +
            '.community-highlight-stack__card, .channel-leaderboard, [data-a-target=""right-column__channel-info""] img { display: none !important; }' +
            '* { animation: none !important; transition: none !important; }';
  var addCss = function () {
    if (!document.head) { setTimeout(addCss, 200); return; }
    var st = document.createElement('style'); st.textContent = css; document.head.appendChild(st);
  };
  addCss();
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
  var saldo = bal ? bal.textContent : '';
  if (!saldo) {
    var sum = q('[data-test-selector=""community-points-summary""]') || q('.community-points-summary');
    var m = sum ? (sum.innerText || '').match(/[0-9][0-9.,]*\s*[KkMm]?/) : null;
    if (m) saldo = m[0].trim();
  }
  return JSON.stringify({ t: v ? v.currentTime : -1, bonus: bonus, saldo: saldo, path: location.pathname });
})()";

        public readonly object L = new object();
        public string Account, LastError, Saldo = "";
        public Partner Current;
        public List<Partner> Lives = new List<Partner>();
        public DateTime WatchStart, LastCheck;
        public double VideoT = -1;
        public bool VideoOk, Paused, NeedLogin, LoggingIn, LightMode, ChatOk;
        public List<string> Favoritos = new List<string>();

        // adiciona/remove um canal dos favoritos (grava no config.json; vale no próximo ciclo)
        public void ToggleFavorito(string login)
        {
            if (string.IsNullOrEmpty(login)) return;
            login = login.ToLowerInvariant();
            Enqueue(() =>
            {
                var c = Config.Load();
                if (Config.LastLoadFailed) { App.Log("config.json está com erro agora; corrija e tente de novo."); return; }
                if (c.Favoritos.Remove(login)) App.Log("Removido dos favoritos: " + login + ".");
                else { c.Favoritos.Add(login); App.Log("Favoritado: " + login + " (prioridade " + c.Favoritos.Count + ")."); }
                c.Save();
            });
        }

        // liga/desliga o modo leve (grava no config.json; o motor troca no próximo ciclo)
        public void SetModoLeve(bool on)
        {
            Enqueue(() =>
            {
                var c = Config.Load();
                if (Config.LastLoadFailed) { App.Log("config.json está com erro agora; corrija e tente trocar o modo de novo."); return; }
                if (c.ModoLeve == on) return;
                c.ModoLeve = on;
                c.Save();
                App.Log(on ? "Modo leve ligado (sem navegador)." : "Modo navegador ligado (resgata bônus de pontos).");
            });
        }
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
            if (light != null) light.Dispose();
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
                // logo depois de trocar de live, confere o vídeo em 15 s (o painel sai do "carregando" rápido)
                bool justSwitched; lock (L) justSwitched = Current != null && VideoT < 0 && (DateTime.Now - WatchStart).TotalSeconds < 90;
                wake.WaitOne(TimeSpan.FromSeconds(errors > 0 || netDown ? 20 : justSwitched ? 15 : cfg.ChecarSeg));
            }
        }
        int errors;
        string myTarget;

        // garante UMA única aba/stream: fecha qualquer outra página que tenha aparecido (pop-up, nova aba etc.)
        void EnforceSingleTab()
        {
            bool mine = false;
            foreach (var t in Json.Arr(br.Cdp.Send("Target.getTargets"), "targetInfos"))
            {
                if (Json.Str(t, "type") != "page") continue;
                var id = Json.Str(t, "targetId");
                if (id == myTarget) { mine = true; continue; }
                try { br.Cdp.Send("Target.closeTarget", new { targetId = id }); App.Log("Aba extra fechada (" + Json.Str(t, "url") + "). Só uma live por vez."); } catch { }
            }
            if (!mine) throw new Exception("a aba principal sumiu; reiniciando o navegador");
        }
        bool netDown, netNotified;
        DateTime netDownSince;
        readonly List<DateTime> launches = new List<DateTime>();
        DateTime lastCrashNotice = DateTime.MinValue;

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
            // navegador reiniciando sem parar? avisa (no máximo 1x por hora)
            launches.Add(DateTime.Now);
            launches.RemoveAll(d => (DateTime.Now - d).TotalMinutes > 15);
            if (launches.Count >= 4 && (DateTime.Now - lastCrashNotice).TotalHours >= 1)
            {
                lastCrashNotice = DateTime.Now;
                App.Notify("info", "LiveStore com problemas", "O navegador reiniciou " + launches.Count + " vezes em 15 min. Abra o painel e veja o registro.");
            }
            br = Browser.Launch(true, null, cfg.Navegador);
            browserStart = DateTime.Now;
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
                App.Notify("login", "Conta da Twitch não conectada", "Clique aqui para entrar na sua conta e começar a assistir.");
                return;
            }
            lock (L) { NeedLogin = false; Account = auth[1]; }
            lastAuthCheck = DateTime.Now;
            App.Log("Navegador headless iniciado. Conta: " + auth[1]);

            string targetId = null;
            foreach (var t in Json.Arr(br.Cdp.Send("Target.getTargets"), "targetInfos"))
                if (Json.Str(t, "type") == "page") { targetId = Json.Str(t, "targetId"); break; }
            if (targetId == null) targetId = Json.Str(br.Cdp.Send("Target.createTarget", new { url = "about:blank" }), "targetId");
            session = Json.Str(br.Cdp.Send("Target.attachToTarget", new { targetId = targetId, flatten = true }), "sessionId");
            myTarget = targetId;

            var ua = Json.Str(br.Cdp.Send("Browser.getVersion"), "userAgent") ?? "";
            Page("Network.setUserAgentOverride", new { userAgent = ua.Replace("HeadlessChrome", "Chrome") });
            Page("Page.enable");
            Page("Page.addScriptToEvaluateOnNewDocument", new { source = PAGE_SETUP });
        }

        DateTime browserStart, lastNav, lastAuthCheck;

        void Go(Partner p)
        {
            Page("Page.navigate", new { url = p == null ? "about:blank" : "https://www.twitch.tv/" + p.Login });
            lastNav = DateTime.Now;
            lock (L)
            {
                // recarregar o mesmo canal não zera o "assistindo há"
                if (Current == null || p == null || Current.Login != p.Login) WatchStart = DateTime.Now;
                Current = p; VideoT = -1; VideoOk = false; Saldo = "";
            }
            stalls = 0;
        }

        Partner Choose(List<Partner> lives, string atual, string forced)
        {
            if (lives.Count == 0) return null;
            if (forced != null) { var f = lives.FirstOrDefault(x => x.Login == forced); if (f != null) return f; }
            // Prioridade (só entre lives que já passaram no filtro: Tibia + !rubinot):
            //   0) live com PrioridadeViewers+ viewers (4.000 por padrão) — a maior delas
            //   1) favoritos, na ordem do config
            //   2) o resto, pela live com mais viewers
            int limite = cfg.PrioridadeViewers;
            var favs = cfg.Favoritos;
            var cur = lives.FirstOrDefault(x => x.Login == atual);
            Func<Partner, int> tier = x =>
            {
                // folga de 10% para a live atual não ficar entrando e saindo da prioridade por oscilação de viewers
                bool isCur = cur != null && x.Login == cur.Login;
                if (limite > 0 && x.Viewers >= (isCur ? limite * 0.9 : limite)) return 0;
                return favs.Contains(x.Login) ? 1 : 2;
            };
            Func<Partner, int> favIdx = x => { int i = favs.IndexOf(x.Login); return i < 0 ? int.MaxValue : i; };
            var best = lives.OrderBy(tier).ThenBy(x => tier(x) == 1 ? favIdx(x) : 0).ThenByDescending(x => x.Viewers).First();
            if (cur == null || best.Login == cur.Login) return best;

            int tb = tier(best), tc = tier(cur);
            if (tb < tc)
            {
                App.Log(tb == 0 ? "Live com " + limite.ToString("N0", new CultureInfo("pt-BR")) + "+ viewers: indo para " + best.Nome + " (" + best.Viewers + ")."
                                : "Favorito ao vivo: indo para " + best.Nome + ".");
                return best;
            }
            if (tb == 1)
            {
                if (favIdx(best) < favIdx(cur)) { App.Log("Favorito com prioridade maior ao vivo: indo para " + best.Nome + "."); return best; }
                return cur;
            }
            // mesmo nível (4k+ ou resto): vai para a de mais viewers, mas sem ficar pulando — o RubinOT credita
            // em blocos de 5 min por canal, então só troca se a outra tiver 15% a mais e já estivermos há 10 min nesta
            DateTime since; lock (L) since = WatchStart;
            bool muitoMaior = best.Viewers >= cur.Viewers * 1.15;
            bool tempoMinimo = (DateTime.Now - since).TotalMinutes >= 10;
            if (muitoMaior && tempoMinimo)
            {
                App.Log("Trocando para a live com mais viewers: " + best.Nome + " (" + best.Viewers + " contra " + cur.Viewers + ").");
                return best;
            }
            return cur;
        }

        volatile LightWatcher light;
        string leveToken, leveLogin, rejectedToken;

        // chamado pela interface a cada 1 s: o painel mostra o estado do modo leve na hora,
        // sem esperar o próximo ciclo do motor
        public void PollLight()
        {
            var lw = light;
            if (lw == null) return;
            var secs = lw.Seconds;
            var chat = lw.ChatJoined;
            lock (L)
            {
                if (!LightMode || Current == null) return;
                VideoT = secs > 0 ? secs : -1;
                VideoOk = lw.HealthyFor(Current.Login);
                ChatOk = chat;
            }
        }

        void TickLeve(bool paused, bool needLogin, string forced, Partner cur)
        {
            if (br != null) { CloseBrowser(); cur = null; App.Log("Modo leve ligado: navegador invisível fechado."); }
            if (paused)
            {
                if (light != null) { light.Dispose(); light = null; App.Log("Pausado."); }
                lock (L) Current = null;
                return;
            }
            if (needLogin)
            {
                try { var l = Twitch.FetchLive(cfg); lock (L) { Lives = l; LastCheck = DateTime.Now; } } catch { }
                return;
            }
            if (leveToken == null)
            {
                // pega o login salvo no perfil (abre o Chrome invisível por um instante e fecha)
                using (var b = Browser.Launch(true, null, cfg.Navegador))
                {
                    var a = b.GetAuth();
                    if (a == null || a[0] == rejectedToken)
                    {
                        lock (L) NeedLogin = true;
                        App.Log("Não conectado na Twitch. Clique em \"Entrar na Twitch\".");
                        App.Notify("login", "Conta da Twitch não conectada", "Clique aqui para entrar na sua conta e começar a assistir.");
                        return;
                    }
                    leveToken = a[0]; leveLogin = a[1];
                    lock (L) Account = a[1];
                }
                App.Log("Modo leve (sem navegador). Conta: " + leveLogin + ".");
            }
            if (light == null) light = new LightWatcher(leveToken, leveLogin);
            if (light.AuthFailed)
            {
                rejectedToken = leveToken;
                light.Dispose(); light = null; leveToken = null;
                lock (L) { NeedLogin = true; Current = null; }
                App.Log("A Twitch recusou o login no modo leve. Clique em \"Entrar na Twitch\".");
                App.Notify("login", "Conta da Twitch desconectada", "A sessão expirou ou foi recusada. Clique aqui para entrar de novo.");
                return;
            }

            bool recovered;
            var lives = FetchLivesTracked(out recovered);
            if (lives == null) return;

            var alvo = Choose(lives, cur == null ? null : cur.Login, forced);
            if (alvo == null)
            {
                light.SetChannel(null);
                if (cur != null) { App.Log("Nenhum parceiro ao vivo. Aguardando."); lock (L) Current = null; }
                return;
            }
            if (cur == null || alvo.Login != cur.Login)
            {
                App.Log("Assistindo (modo leve) " + alvo.Nome + " (" + alvo.Viewers + " viewers) - " + Cut(alvo.Title, 70));
                light.SetChannel(alvo.Login);
                lock (L) { Current = alvo; WatchStart = DateTime.Now; VideoT = -1; VideoOk = false; Saldo = ""; }
                return;
            }
            lock (L)
            {
                Current.Viewers = alvo.Viewers; Current.Title = alvo.Title; Current.Game = alvo.Game;
                var secs = light.Seconds;
                VideoT = secs > 0 ? secs : -1;
                VideoOk = light.HealthyFor(alvo.Login);
                Saldo = "";
                ChatOk = light.ChatJoined;
            }
        }

        // busca quem está ao vivo; se a internet cair, avisa (2 min) e marca para tentar de novo em 20 s
        List<Partner> FetchLivesTracked(out bool recovered)
        {
            recovered = false;
            List<Partner> lives;
            try { lives = Twitch.FetchLive(cfg); }
            catch (WebException e)
            {
                if (!netDown) { App.Log("Sem conexão com a Twitch (" + e.Message + "). Tentando de novo a cada 20 s..."); netDownSince = DateTime.Now; }
                netDown = true;
                if (!netNotified && (DateTime.Now - netDownSince).TotalMinutes >= 2)
                {
                    netNotified = true;
                    App.Notify("info", "LiveStore sem conexão", "Não consigo falar com a Twitch há 2 minutos. Vou continuar tentando sozinho.");
                }
                lock (L) LastError = "sem conexão com a Twitch";
                return null;
            }
            recovered = netDown;
            if (netDown)
            {
                netDown = false;
                App.Log("Conexão com a Twitch restabelecida.");
                if (netNotified) App.Notify("info", "LiveStore reconectado", "A conexão com a Twitch voltou. Voltando a assistir.");
                netNotified = false;
            }
            lock (L) { Lives = lives; LastCheck = DateTime.Now; }
            return lives;
        }

        void Tick()
        {
            cfg = Config.Load();
            lock (L) { LightMode = cfg.ModoLeve; Favoritos = cfg.Favoritos.ToList(); }
            bool paused, needLogin; string forced; Partner cur;
            lock (L) { paused = Paused; needLogin = NeedLogin; forced = Forced; cur = Current; }

            if (cfg.ModoLeve) { TickLeve(paused, needLogin, forced, cur); return; }
            if (light != null) { light.Dispose(); light = null; leveToken = null; lock (L) Current = null; cur = null; App.Log("Modo leve desligado: voltando ao navegador."); }

            if (paused) { if (br != null) { CloseBrowser(); App.Log("Pausado. Navegador fechado."); } return; }
            if (!needLogin) EnsureBrowser();
            if (br != null) { try { EnforceSingleTab(); } catch { CloseBrowser(); throw; } }
            if (br == null)
            {
                // sem login não abre navegador, mas mostra no painel quem está ao vivo
                try { var l = Twitch.FetchLive(cfg); lock (L) { Lives = l; LastCheck = DateTime.Now; } } catch { }
                return;
            }

            // sessão ainda válida? (a Twitch pode deslogar a conta) — checado a cada 5 min
            string[] auth = new string[0];
            if ((DateTime.Now - lastAuthCheck).TotalMinutes >= 5)
            {
                try { auth = br.GetAuth(); lastAuthCheck = DateTime.Now; }
                catch (Exception e) { App.Log("Aviso: checagem de login demorou (" + e.Message + "); tento de novo no próximo ciclo."); }
            }
            if (auth == null)
            {
                App.Log("A sessão da Twitch expirou. Clique em \"Entrar na Twitch\" de novo.");
                App.Notify("login", "Conta da Twitch desconectada", "A sessão expirou ou você saiu da conta. Clique aqui para entrar de novo.");
                CloseBrowser();
                lock (L) NeedLogin = true;
                return;
            }

            bool recovered;
            var lives = FetchLivesTracked(out recovered);
            if (lives == null) return;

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
            // manutenção de memória: o player da Twitch cresce em abas abertas por muitas horas
            if ((DateTime.Now - browserStart).TotalHours >= 24) { App.Log("Reinício programado do navegador (24 h), para liberar memória."); CloseBrowser(); WakeNow(); return; }
            if ((DateTime.Now - lastNav).TotalHours >= 4) { App.Log("Recarregando a aba (4 h na mesma página), para liberar memória."); Go(alvo); return; }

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
                    // já está logado? então não abre janela nenhuma
                    try
                    {
                        using (var chk = Browser.Launch(true, null, cfg.Navegador))
                        {
                            var already = chk.GetAuth();
                            if (already != null && already[0] != rejectedToken) // token recusado pela Twitch não vale
                            {
                                App.Log("Você já está conectado como " + already[1] + ". Não precisa entrar de novo.");
                                lock (L) Account = already[1];
                                return;
                            }
                        }
                    }
                    catch (Exception e) { App.Log("Aviso: não consegui conferir o login antes (" + e.Message + ")."); }
                    App.Log("Abrindo janela da Twitch. Entre na sua conta; ela fecha sozinha quando o login terminar (ou feche você mesmo).");
                    using (var p = Browser.LaunchPlain("https://www.twitch.tv/login", cfg.Navegador))
                    {
                        // sem controlar a janela: só observa o título. Na página de login ele contém "Log In"/"Entrar";
                        // depois do login a Twitch redireciona para a home e o título vira só "Twitch".
                        bool sawLoginPage = false, done = false;
                        var sw = Stopwatch.StartNew();
                        while (!stop && !p.HasExited && sw.Elapsed.TotalMinutes < 15)
                        {
                            Thread.Sleep(1000);
                            string title = "";
                            try { p.Refresh(); title = p.MainWindowTitle ?? ""; } catch { }
                            var tl = title.ToLowerInvariant();
                            bool loginPage = tl.Contains("log in") || tl.Contains("login") || tl.Contains("entrar") || tl.Contains("sign up") || tl.Contains("cadastr");
                            if (loginPage) sawLoginPage = true;
                            else if (sawLoginPage && tl.Contains("twitch")) { done = true; break; }
                            // abriu direto na home (já estava logado): fecha sozinho depois de alguns segundos
                            else if (!sawLoginPage && tl.Contains("twitch") && sw.Elapsed.TotalSeconds > 8) { done = true; break; }
                        }
                        if (done) { App.Log("Login detectado. Salvando a sessão..."); Thread.Sleep(3000); }
                        if (!p.HasExited)
                        {
                            try { p.CloseMainWindow(); } catch { }  // fechamento normal: o Chrome grava os cookies
                            if (!p.WaitForExit(8000)) try { p.Kill(); } catch { }
                        }
                    }
                    Thread.Sleep(1000);
                    // confere de verdade pelo navegador invisível
                    using (var b = Browser.Launch(true, null, cfg.Navegador))
                    {
                        var a = b.GetAuth();
                        if (a != null && a[0] != rejectedToken) { App.Log("Conectado como " + a[1] + "."); lock (L) Account = a[1]; leveToken = null; }
                        else App.Log("Login não concluído. Tente \"Entrar na Twitch\" de novo.");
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

    // ───────────────────────── Atualização (sempre pergunta; só instala .exe assinado pela chave do autor) ─────────────────────────
    static class Updater
    {
        public const string Version = "1.11";
        const string Repo = "ottospike/LiveStore";
        const string Api = "https://api.github.com/repos/" + Repo + "/releases/latest";
        const string Page = "https://github.com/" + Repo + "/releases/latest";
        // Chave PÚBLICA do autor. Só confere assinaturas; a chave privada nunca sai do PC do autor.
        const string PublicKey = "<RSAKeyValue><Modulus>tBhBJD9jK1WMaF2tKWirPtIM09cA/IVld8rdWdH5Cv9hxkxU8F4/H3414XpMPIZK+tRb5tawyfxg2BOF7SVfVxqOL8hyoYFuqpu2sQmwzrLLFTT72z5ddeptIYSDBd6XzPSfUzHvdoUJABKYjQY96pmV2+tbv+wQKiECuzOFHuJUXR46m34FiniQmWMt5D59xbYjsADPsMCDpwaUteJBK0puddd8HR0r2BWURgxOJ0Wo7mXPqMsEJE8P/OgabR3WTkLktWygLzL2ESPbnsGaybt4mi6dhBr8FjwCdIRT6EpnQVt3f6ybID4WChvSW9jPBNscl90OiiixzTIQPS4SYy5lii3WTEbe6UnB27HwrrqMA05ERJ1SmmZgMcIZ1kyWUOwrLqyeywygJ76tYZOLzL33XA2UIxxlZYcLG+L5RKI5dTFhphA2/O1K86LWZw0HiQRohPBy9KGmoeZbLbTWk8t4pfWA26722W4JnjXfselgtys7H+vGzDz0Z2tz6WUB</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";
        public static Action QuitApp; // definido pela bandeja: encerra o app de forma limpa
        public static volatile string Available;   // versão nova encontrada pela checagem automática
        static volatile bool installing;

        static string FetchLatestTag()
        {
            var req = (HttpWebRequest)WebRequest.Create(Api);
            req.UserAgent = "LiveStore";
            req.Accept = "application/vnd.github+json";
            req.Timeout = 10000; req.ReadWriteTimeout = 10000;
            try
            {
                using (var r = req.GetResponse())
                using (var sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                    return Json.Str(Json.Parse(sr.ReadToEnd()), "tag_name");
            }
            catch (WebException e) { if (e.Response != null) e.Response.Close(); throw; }
        }

        static bool ValidTag(string tag)
        {
            return !string.IsNullOrEmpty(tag) && tag.All(c => char.IsDigit(c) || c == '.' || c == 'v' || c == 'V') && Parse(tag) != null;
        }

        // checagem em segundo plano: não mostra nada se não houver versão nova
        public static void AutoCheck(Control ui, Action<string> found)
        {
            Task.Run(() =>
            {
                try
                {
                    var tag = FetchLatestTag();
                    if (ValidTag(tag) && Parse(tag) > Parse(Version))
                    {
                        Available = tag;
                        ui.BeginInvoke(new Action(() => found(tag)));
                    }
                }
                catch { } // sem internet etc.: tenta de novo na próxima checagem
            });
        }

        public static void InstallAvailable(Control ui)
        {
            if (Available != null) Install(ui, Available);
        }

        static System.Version Parse(string tag)
        {
            System.Version v;
            var t = (tag ?? "").Trim().TrimStart('v', 'V');
            if (t.IndexOf('.') < 0) t += ".0";
            return System.Version.TryParse(t, out v) ? v : null;
        }

        static byte[] Download(string url, int maxBytes) { return Download(url, maxBytes, null); }

        static byte[] Download(string url, int maxBytes, Action<int> percent)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "LiveStore";
            req.Timeout = 20000; req.ReadWriteTimeout = 20000;
            req.AllowAutoRedirect = true;
            WebResponse resp;
            try { resp = req.GetResponse(); }
            catch (WebException e) { if (e.Response != null) e.Response.Close(); throw; }
            using (var r = resp)
            using (var st = r.GetResponseStream())
            using (var ms = new MemoryStream())
            {
                long total = r.ContentLength;
                var buf = new byte[16384]; int n;
                while ((n = st.Read(buf, 0, buf.Length)) > 0)
                {
                    ms.Write(buf, 0, n);
                    if (ms.Length > maxBytes) throw new Exception("arquivo maior que o esperado");
                    if (percent != null && total > 0) percent((int)(ms.Length * 100 / total));
                }
                return ms.ToArray();
            }
        }

        static bool SignatureOk(byte[] data, byte[] sig)
        {
            using (var rsa = new System.Security.Cryptography.RSACryptoServiceProvider())
            {
                rsa.FromXmlString(PublicKey);
                return rsa.VerifyData(data, "SHA256", sig);
            }
        }

        // apaga a cópia antiga deixada pela última atualização
        public static void CleanupOld()
        {
            try { var old = Application.ExecutablePath + ".old"; if (File.Exists(old)) File.Delete(old); } catch { }
        }

        public static void Check(Control ui)
        {
            Task.Run(() =>
            {
                string tag = null, err = null;
                try { tag = FetchLatestTag(); }
                catch (Exception e) { err = e.Message; }
                ui.BeginInvoke(new Action(() =>
                {
                    var mine = Parse(Version);
                    var remote = Parse(tag);
                    // a tag vai na URL de download: só aceita v/V, dígitos e pontos
                    if (err != null || remote == null || tag.Any(c => !(char.IsDigit(c) || c == '.' || c == 'v' || c == 'V')))
                    {
                        App.Log("Não consegui verificar atualização: " + (err ?? "resposta inválida"));
                        MessageBox.Show("Não consegui verificar agora. Tente de novo mais tarde.", "LiveStore");
                        return;
                    }
                    if (!(remote > mine)) { MessageBox.Show("Você já está na versão mais recente (v" + Version + ").", "LiveStore"); return; }

                    App.Log("Nova versão disponível: " + tag + " (atual: v" + Version + ").");
                    var ask = MessageBox.Show("Nova versão disponível: " + tag + " (você está na v" + Version + ").\n\n" +
                        "Atualizar agora? O LiveStore baixa do GitHub, confere a assinatura digital e reinicia sozinho. Seu login continua salvo.",
                        "LiveStore", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                    if (ask != DialogResult.Yes) return;
                    Install(ui, tag);
                }));
            });
        }

        static void Install(Control ui, string tag)
        {
            if (installing) return;
            installing = true;
            App.Log("Baixando " + tag + "...");
            var prog = new UpdateProgress(tag);
            prog.Show();
            Action<string, int> step = (text, pct) => { try { prog.BeginInvoke(new Action(() => prog.Set(text, pct))); } catch { } };
            Task.Run(() =>
            {
                string fail = null;
                try
                {
                    var baseUrl = "https://github.com/" + Repo + "/releases/download/" + tag + "/";
                    step("Baixando " + tag + "…", 0);
                    var exe = Download(baseUrl + "LiveStore.exe", 5 * 1024 * 1024, pct => step("Baixando " + tag + "… " + pct + "%", pct * 85 / 100));
                    var sig = Download(baseUrl + "LiveStore.exe.sig", 4096);
                    step("Conferindo assinatura digital…", 90);
                    if (!SignatureOk(exe, sig)) throw new Exception("ASSINATURA INVÁLIDA, atualização recusada por segurança");
                    App.Log("Assinatura conferida. Instalando " + tag + "...");
                    step("Assinatura OK. Instalando e reiniciando…", 100);
                    Thread.Sleep(700);

                    var path = Application.ExecutablePath;
                    var old = path + ".old";
                    try { if (File.Exists(old)) File.Delete(old); } catch { }
                    File.Move(path, old);                 // o Windows permite renomear o exe em uso
                    try { File.WriteAllBytes(path, exe); }
                    catch { try { File.Move(old, path); } catch { } throw; }

                    // abre a versão nova, que espera este processo sair (instância única)
                    App.Start(new ProcessStartInfo(path, "--atualizado --wait-pid " + Process.GetCurrentProcess().Id) { UseShellExecute = false });
                }
                catch (Exception e) { fail = e.Message; }
                ui.BeginInvoke(new Action(() =>
                {
                    prog.Close();
                    if (fail != null)
                    {
                        installing = false;
                        App.Log("Atualização falhou: " + fail);
                        var r = MessageBox.Show("Não foi possível atualizar: " + fail + "\n\nAbrir a página de download?", "LiveStore", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                        if (r == DialogResult.Yes) App.Start(Page);
                        return;
                    }
                    App.Log("Atualizado para " + tag + ". Reiniciando...");
                    if (QuitApp != null) QuitApp(); else Application.Exit();
                }));
            });
        }
    }

    // janelinha com barra de progresso da atualização
    class UpdateProgress : Form
    {
        readonly Label text = new Label();
        readonly ThemedProgressBar bar = new ThemedProgressBar();
        readonly Font uiFont = Ui.CreateFont(9.5f, FontStyle.Regular);

        public UpdateProgress(string tag)
        {
            Text = "Atualizando o LiveStore";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ControlBox = false; MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = true; TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleDimensions = new SizeF(96f, 96f); AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(380, 96);
            BackColor = Ui.Background; ForeColor = Ui.Text;
            Font = uiFont;
            DoubleBuffered = true;
            text.SetBounds(18, 14, 344, 28);
            text.TextAlign = ContentAlignment.MiddleLeft;
            text.AutoEllipsis = true;
            text.UseMnemonic = false;
            text.Text = "Preparando " + tag + "…";
            bar.SetBounds(18, 54, 344, 12);
            bar.Minimum = 0;
            bar.Maximum = 100;
            Controls.Add(text); Controls.Add(bar);
        }

        public void Set(string t, int pct)
        {
            text.Text = t;
            bar.Value = Math.Max(0, Math.Min(100, pct));
            bar.Invalidate();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Ui.DarkTitleBar(Handle);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) uiFont.Dispose();
        }

        sealed class ThemedProgressBar : ProgressBar
        {
            public ThemedProgressBar()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
                DoubleBuffered = true;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var bounds = ClientRectangle;
                if (bounds.Width < 2 || bounds.Height < 2) return;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var track = Ui.Rounded(bounds, bounds.Height / 2))
                using (var background = new SolidBrush(Ui.Raised))
                using (var fill = new SolidBrush(Ui.Accent))
                {
                    e.Graphics.FillPath(background, track);
                    var state = e.Graphics.Save();
                    e.Graphics.SetClip(track, CombineMode.Intersect);
                    e.Graphics.FillRectangle(fill, 0, 0, bounds.Width * Value / Maximum, bounds.Height);
                    e.Graphics.Restore(state);
                }
            }
        }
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
        static readonly CultureInfo DisplayCulture = CultureInfo.GetCultureInfo("pt-BR");

        readonly Engine eng;
        readonly Label account = Ui.Label("", Ui.Muted), channel = Ui.Label("", Ui.Text), details = Ui.Label("", Ui.Muted);
        readonly UiCoins coins = new UiCoins();
        readonly UiPlayback video = new UiPlayback();
        readonly Bitmap logo;
        readonly Icon logoIcon;
        readonly UiPill status = new UiPill(), pinned = new UiPill();
        readonly UiButton login = new UiButton(), update = new UiButton();
        readonly FlowLayoutPanel actions = new FlowLayoutPanel();
        readonly LiveList lives = new LiveList();
        readonly ToolTip tips = new ToolTip();
        readonly List<Font> fonts = new List<Font>();
        DateTime lastListUpdate;
        bool showLogin, showUpdate;

        public event EventHandler HiddenToTray;

        public Panel(Engine engine, Icon icon)
        {
            eng = engine;
            Text = "LiveStore v" + Updater.Version + " — RubinOT Live Coins";
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(544, 474);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Ui.Background;
            ForeColor = Ui.Text;
            Font = OwnFont(9f, FontStyle.Regular);
            logo = LoadLogo();
            logoIcon = CreateLogoIcon(logo);
            Icon = logoIcon ?? icon;
            DoubleBuffered = true;

            var layout = Grid(new[] { 100f }, 65, -1, -1, 0);
            layout.Padding = new Padding(14, 10, 14, 12);

            var header = Grid(new[] { 0f, 100f, 0f }, 34, 20);
            header.ColumnStyles[0] = new ColumnStyle(SizeType.Absolute, logo == null ? 0 : 52);
            header.ColumnStyles[2] = new ColumnStyle(SizeType.Absolute, 172);
            header.Padding = new Padding(2, 0, 2, 0);
            if (logo != null)
            {
                var mark = new PictureBox { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 12, 0) };
                mark.Paint += (s, e) =>
                {
                    int side = Math.Min(mark.Width, Ui.Scale(40, e.Graphics.DpiY));
                    Ui.DrawLogo(e.Graphics, logo, new Rectangle(0, (mark.Height - side) / 2, side, side));
                };
                header.Controls.Add(mark, 0, 0);
                header.SetRowSpan(mark, 2);
            }
            header.Controls.Add(Heading("LiveStore", 19f), 1, 0);
            header.Controls.Add(account, 1, 1);
            status.Margin = new Padding(0, 8, 0, 8);
            status.Font = OwnFont(9.5f, FontStyle.Bold);
            header.Controls.Add(status, 2, 0);
            header.SetRowSpan(status, 2);
            layout.Controls.Add(header, 0, 0);

            var now = Card(new[] { 100f }, 20, 34, 21, 26, 21, -1);
            now.AutoSize = true;
            now.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            channel.Font = OwnFont(18f, FontStyle.Bold);
            coins.Font = OwnFont(11.5f, FontStyle.Bold);
            video.Font = OwnFont(8.5f, FontStyle.Regular);
            now.Controls.Add(Heading("Agora"), 0, 0);
            now.Controls.Add(channel, 0, 1);
            now.Controls.Add(details, 0, 2);
            now.Controls.Add(coins, 0, 3);
            now.Controls.Add(video, 0, 4);
            tips.SetToolTip(coins, "Estimativa: 10 Live Coins a cada 5 min assistidos. Só conta com o personagem online no jogo e a conta da Twitch vinculada ao RubinOT.");

            pinned.Font = OwnFont(9f, FontStyle.Bold);
            pinned.SetTone(Ui.AccentLight, Ui.AccentDeep);
            pinned.Dock = DockStyle.None;
            pinned.Anchor = AnchorStyles.Left;
            pinned.AutoSize = true;
            pinned.Padding = new Padding(12, 0, 12, 0);
            pinned.Margin = new Padding(0, 4, 0, 0);
            pinned.MinimumSize = new Size(0, 26);
            pinned.Cursor = Cursors.Hand;
            pinned.Visible = false;
            pinned.Click += (s, a) => TrayApp.ReturnToAutomatic(eng);
            now.Controls.Add(pinned, 0, 5);
            layout.Controls.Add(now, 0, 1);

            actions.Dock = DockStyle.Fill;
            actions.AutoSize = true;
            actions.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            actions.WrapContents = false;
            actions.Margin = new Padding(0, 0, 0, 8);
            login.Text = "Entrar na Twitch";
            login.Primary = true;
            login.Dock = DockStyle.None;
            login.Size = new Size(160, 34);
            login.Margin = new Padding(0, 0, 8, 0);
            login.Click += (s, a) => eng.RequestLogin();
            update.Primary = true;
            update.Dock = DockStyle.None;
            update.Size = new Size(160, 34);
            update.Click += (s, a) => Updater.InstallAvailable(this);
            actions.Controls.Add(login);
            actions.Controls.Add(update);
            UpdateActions();
            layout.Controls.Add(actions, 0, 2);

            var liveCard = Card(new[] { 47f, 53f }, 26, 24, 0);
            liveCard.Margin = Padding.Empty;
            liveCard.Controls.Add(Heading("Ao vivo agora"), 0, 0);
            var hint = Ui.Label("duplo clique fixa · botão direito favorita", Ui.Muted);
            hint.Font = OwnFont(8.5f, FontStyle.Regular);
            hint.TextAlign = ContentAlignment.MiddleRight;
            liveCard.Controls.Add(hint, 1, 0);
            lives.AccessibleName = "Parceiros ao vivo";
            lives.DoubleClick += (s, a) =>
            {
                if (lives.SelectedItems.Count == 0) return;
                var selected = (string)lives.SelectedItems[0].Tag;
                lock (eng.L) eng.Forced = selected;
                App.Log("Canal fixado manualmente: " + selected);
                eng.WakeNow();
            };
            // botão direito num canal: favoritar / fixar
            var ctx = new ContextMenuStrip { Renderer = new UiMenuRenderer(), ShowImageMargin = false };
            var miFav = new ToolStripMenuItem("Favoritar");
            var miFix = new ToolStripMenuItem("Fixar este canal");
            ctx.Items.Add(miFav); ctx.Items.Add(miFix);
            ctx.Opening += (s, a) =>
            {
                if (lives.SelectedItems.Count == 0) { a.Cancel = true; return; }
                var sel = (string)lives.SelectedItems[0].Tag;
                bool fav; lock (eng.L) fav = eng.Favoritos.Contains(sel);
                miFav.Text = fav ? "Remover dos favoritos" : "Favoritar";
            };
            miFav.Click += (s, a) =>
            {
                if (lives.SelectedItems.Count == 0) return;
                eng.ToggleFavorito((string)lives.SelectedItems[0].Tag);
            };
            miFix.Click += (s, a) =>
            {
                if (lives.SelectedItems.Count == 0) return;
                var selected = (string)lives.SelectedItems[0].Tag;
                lock (eng.L) eng.Forced = selected;
                App.Log("Canal fixado manualmente: " + selected);
                eng.WakeNow();
            };
            lives.ContextMenuStrip = ctx;
            var liveHeader = lives.CreateHeader();
            liveCard.Controls.Add(liveHeader, 0, 1);
            liveCard.SetColumnSpan(liveHeader, 2);
            var viewport = new UiListViewport(lives);
            liveCard.Controls.Add(viewport, 0, 2);
            liveCard.SetColumnSpan(viewport, 2);
            layout.Controls.Add(liveCard, 0, 3);

            Controls.Add(layout);
        }

        public void ShowUpdate(string tag)
        {
            update.Text = "Atualizar p/ v" + tag.TrimStart('v', 'V');
            showUpdate = true;
            UpdateActions();
        }

        void UpdateActions()
        {
            login.Visible = showLogin;
            update.Visible = showUpdate;
            actions.Visible = showLogin || showUpdate;
        }

        public void SyncAutostart() { }
        public void AppendLog(string line) { }
        public void UpdatePreview() { }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Ui.DarkTitleBar(Handle);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            SizeF dpi = CurrentAutoScaleDimensions;
            int width = (int)Math.Ceiling(440 * dpi.Width / 96f);
            int height = (int)Math.Ceiling(400 * dpi.Height / 96f);
            var area = Screen.FromControl(this).WorkingArea;
            var minimum = SizeFromClientSize(new Size(width, height));
            MinimumSize = new Size(Math.Min(minimum.Width, area.Width), Math.Min(minimum.Height, area.Height));
            if (Width > area.Width || Height > area.Height)
            {
                Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
                Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (WindowState == FormWindowState.Minimized) HideToTray();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            HideToTray();
        }

        void HideToTray()
        {
            if (!Visible) return;
            Hide();
            var handler = HiddenToTray;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        static UiGrid Grid(float[] columns, params int[] rows)
        {
            var table = new UiGrid { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = columns.Length, RowCount = rows.Length };
            foreach (float size in columns) table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, size));
            foreach (int size in rows)
            {
                if (size < 0) table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                else if (size == 0) table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                else table.RowStyles.Add(new RowStyle(SizeType.Absolute, size));
            }
            return table;
        }

        static TableLayoutPanel Card(float[] columns, params int[] rows)
        {
            var table = Grid(columns, rows);
            table.DrawBorder = true;
            table.BackColor = Ui.Card;
            table.Padding = new Padding(12, 8, 12, 8);
            table.Margin = new Padding(0, 0, 0, 8);
            return table;
        }

        Font OwnFont(float size, FontStyle style)
        {
            var font = Ui.CreateFont(size, style);
            fonts.Add(font);
            return font;
        }

        Label Heading(string text, float size = 10f)
        {
            var label = Ui.Label(text, Ui.Text);
            label.Font = OwnFont(size, FontStyle.Bold);
            return label;
        }

        static Bitmap LoadLogo()
        {
            try
            {
                string path = Path.Combine(App.Data, "logo.png");
                if (!File.Exists(path)) return null;
                using (var copy = new MemoryStream(File.ReadAllBytes(path)))
                using (var decoded = new Bitmap(copy))
                {
                    // reduz uma vez (máx. 128 px) para não reamostrar um arquivo enorme a cada pintura
                    double k = Math.Min(1.0, 128.0 / Math.Max(decoded.Width, decoded.Height));
                    int w = Math.Max(1, (int)Math.Round(decoded.Width * k)), h = Math.Max(1, (int)Math.Round(decoded.Height * k));
                    var small = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    using (var g = Graphics.FromImage(small))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(decoded, 0, 0, w, h);
                    }
                    return small;
                }
            }
            catch { return null; }
        }

        static Icon CreateLogoIcon(Bitmap image)
        {
            if (image == null) return null;
            try
            {
                using (var square = new Bitmap(64, 64))
                {
                    using (var graphics = Graphics.FromImage(square))
                        Ui.DrawLogo(graphics, image, new Rectangle(0, 0, 64, 64));
                    return Ui.CopyIcon(square);
                }
            }
            catch { return null; }
        }

        public void UpdateView(TrayApp.Snap s)
        {
            account.Text = s.NeedLogin ? "não conectada" : (s.Account ?? "verificando…");
            status.Text = s.State;
            status.SetTone(s.Tone, s.Tint);
            if (tips.GetToolTip(status) != s.StatusText) tips.SetToolTip(status, s.StatusText);
            channel.Text = s.Channel ?? "Nenhum canal em exibição";
            details.Text = s.Channel == null ? "" :
                "há " + s.WatchTime + " · " + s.Viewers.ToString("N0", DisplayCulture) + " espectadores";
            coins.Text = "≈ +" + s.SessionCoins.ToString("N0", DisplayCulture) + " Live Coins nesta sessão";
            video.Text = s.VideoText;
            pinned.Text = s.Forced == null ? "" : "Fixado · " + s.Forced + "  ·  Voltar ao automático";
            pinned.Visible = s.Forced != null;
            string pinnedHint = s.Forced == null ? "" : "Canal fixado: " + s.Forced + ". Clique para voltar ao automático.";
            if (tips.GetToolTip(pinned) != pinnedHint) tips.SetToolTip(pinned, pinnedHint);

            bool needsLogin = s.NeedLogin && !s.LoggingIn;
            if (showLogin != needsLogin)
            {
                showLogin = needsLogin;
                UpdateActions();
            }

            if (s.LastCheck != lastListUpdate)
            {
                lastListUpdate = s.LastCheck;
                lives.ReplaceRows(s.Lives, s.Favoritos);
            }
            lives.SetCurrent(s.ChannelLogin);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tips.Dispose();
            base.Dispose(disposing);
            if (disposing)
            {
                foreach (var font in fonts) font.Dispose();
                fonts.Clear();
                if (logoIcon != null) logoIcon.Dispose();
                if (logo != null) logo.Dispose();
            }
        }
    }

    // ───────────────────────── Bandeja ─────────────────────────
    class TrayApp : ApplicationContext
    {
        public class Snap
        {
            public string Account, State, StatusText, ChannelLogin, Channel, WatchTime, VideoText, Forced;
            public List<Partner> Lives;
            public List<string> Favoritos;
            public DateTime LastCheck;
            public int Viewers, SessionCoins;
            public bool Paused, NeedLogin, LoggingIn, LightMode;
            public Color Tone, Tint, IconColor;

            public bool Watching
            {
                get { return ChannelLogin != null && !Paused && !NeedLogin && !LoggingIn; }
            }
        }

        readonly Engine eng = new Engine();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly ToolStripMenuItem miStatus = new ToolStripMenuItem(), miPause = new ToolStripMenuItem("Pausar");
        readonly ToolStripMenuItem miStart = new ToolStripMenuItem("Iniciar com o Windows") { CheckOnClick = true };
        readonly ToolStripMenuItem miLeve = new ToolStripMenuItem("Modo leve (sem navegador)") { CheckOnClick = true };
        readonly ToolStripMenuItem miLogin = new ToolStripMenuItem("Entrar na Twitch");
        readonly ToolStripMenuItem miAuto = new ToolStripMenuItem("Voltar ao automático");
        readonly ToolStripMenuItem miOpen = new ToolStripMenuItem("Abrir a live no navegador");
        readonly ToolStripMenuItem miPrint = new ToolStripMenuItem("Ver print da aba");
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 1000 };
        readonly Stopwatch sessionClock = new Stopwatch();
        double sessionSeconds;
        readonly Dictionary<Color, Icon> icons = new Dictionary<Color, Icon>();
        readonly Font menuFont, defaultItemFont;
        readonly Panel panel;
        bool warnedHidden, disposed;
        string lastNoticeKind;

        public TrayApp(bool startHidden, bool firstRun)
        {
            if (firstRun)
            {
                var r = MessageBox.Show("Quer que o LiveStore inicie junto com o Windows?\n\nVocê pode mudar isso depois no menu da bandeja.",
                    "LiveStore", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                Autostart.Set(r == DialogResult.Yes);
                App.Log("Iniciar com o Windows: " + (r == DialogResult.Yes ? "ativado" : "desativado") + ".");
            }

            menu.Renderer = new UiMenuRenderer();
            menu.BackColor = Ui.Card;
            menu.ForeColor = Ui.Text;
            menuFont = Ui.CreateFont(9f, FontStyle.Regular);
            menu.Font = menuFont;
            miStatus.Enabled = false;
            menu.Items.Add(miStatus);
            var show = menu.Items.Add("Abrir painel", null, (s, a) => ShowPanel());
            defaultItemFont = new Font(menu.Font, FontStyle.Bold);
            show.Font = defaultItemFont;
            menu.Opened += (s, a) => show.Select();

            menu.Items.Add(miLogin);
            miLogin.Click += (s, a) => eng.RequestLogin();
            menu.Items.Add(miPause);
            miPause.Click += (s, a) => { lock (eng.L) eng.Paused = !eng.Paused; eng.WakeNow(); };
            menu.Items.Add(miAuto);
            miAuto.Click += (s, a) => ReturnToAutomatic(eng);
            menu.Items.Add(miOpen);
            miOpen.Click += (s, a) =>
            {
                var snap = Take();
                if (snap.Watching) App.Start("https://www.twitch.tv/" + snap.ChannelLogin);
            };

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miLeve);
            miLeve.ToolTipText = "Ligado: quase não usa memória nem internet, e as Live Coins contam igual. Desligado: usa o navegador invisível e também resgata o bônus de pontos do canal.";
            miLeve.Click += (s, a) => { bool on; lock (eng.L) on = !eng.LightMode; eng.SetModoLeve(on); };
            menu.Items.Add(miStart);
            miStart.Click += (s, a) => Autostart.Set(miStart.Checked);
            menu.Items.Add("Verificar atualização", null, (s, a) => Updater.Check(panel));

            menu.Items.Add(new ToolStripSeparator());
            string notepad = Path.Combine(Environment.SystemDirectory, "notepad.exe");
            menu.Items.Add("Abrir configuração", null, (s, a) => App.Start(notepad, "\"" + App.ConfigFile + "\""));
            menu.Items.Add("Abrir registro", null, (s, a) => App.Start(notepad, "\"" + App.LogFile + "\""));
            menu.Items.Add(miPrint);
            miPrint.Click += (s, a) => OpenScreenshot();
            menu.Items.Add("Abrir pasta", null, (s, a) => App.Start(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "\"" + App.Data + "\""));

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Sair", null, (s, a) => Quit());
            menu.Opening += (s, a) => UpdateMenu();

            panel = new Panel(eng, Ico(Ui.Accent));
            GC.KeepAlive(panel.Handle); // permite BeginInvoke mesmo com o painel ainda escondido

            // outra cópia do exe foi aberta: mostra o painel desta em vez de rodar duas
            var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowEventName);
            var waiter = new Thread(() =>
            {
                while (true)
                {
                    showEvent.WaitOne();
                    try { panel.BeginInvoke(new Action(ShowPanel)); } catch { }
                }
            }) { IsBackground = true };
            waiter.Start();
            panel.HiddenToTray += (s, a) =>
            {
                if (warnedHidden) return;
                warnedHidden = true;
                lastNoticeKind = "info";
                tray.ShowBalloonTip(5000, "LiveStore", "LiveStore continua rodando aqui na bandeja", ToolTipIcon.Info);
            };
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += (s, a) => ShowPanel();
            tray.MouseClick += (s, a) => { if (a.Button == MouseButtons.Left) ShowPanel(); }; // clique simples também abre
            tray.BalloonTipClicked += (s, a) =>
            {
                if (lastNoticeKind == "login") eng.RequestLogin();
                else if (lastNoticeKind == "update") Updater.InstallAvailable(panel);
                else ShowPanel();
            };
            Update();
            tray.Visible = true;
            Updater.QuitApp = Quit;
            updTimer.Tick += (s, a) => AutoUpdateTick();
            updTimer.Start();
            eng.Start();
            timer.Tick += (s, a) => Update();
            timer.Start();
            if (!startHidden) ShowPanel();
        }

        void UpdateMenu()
        {
            var snap = Take();
            miStatus.Text = Shorten(snap.StatusText, 60);
            miPause.Text = snap.Paused ? "Retomar" : "Pausar";
            miLogin.Enabled = !snap.LoggingIn;
            miAuto.Enabled = snap.Forced != null;
            miOpen.Enabled = snap.Watching;
            miPrint.Enabled = snap.Watching && !snap.LightMode;
            miLeve.Checked = snap.LightMode;
            miStart.Checked = Autostart.Get();
        }

        internal static void ReturnToAutomatic(Engine engine)
        {
            lock (engine.L) engine.Forced = null;
            App.Log("Modo automático.");
            engine.WakeNow();
        }

        void OpenScreenshot()
        {
            var snap = Take();
            if (!snap.Watching || snap.LightMode) return;
            eng.RequestScreenshot(image =>
            {
                if (image == null)
                {
                    App.Log("Sem aba aberta para tirar print.");
                    return;
                }

                string path;
                using (image)
                {
                    path = Path.Combine(Path.GetTempPath(), "livestore_print.jpg");
                    image.Save(path, System.Drawing.Imaging.ImageFormat.Jpeg);
                }
                App.Start(path);
            });
        }

        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr hWnd, int cmd);

        void ShowPanel()
        {
            panel.UpdateView(Take());
            panel.Show();
            // o painel foi escondido minimizado: restaura de verdade (senão fica fora da tela, "tela preta")
            if (panel.WindowState == FormWindowState.Minimized) panel.WindowState = FormWindowState.Normal;
            ShowWindow(panel.Handle, 9); // SW_RESTORE
            panel.PerformLayout();
            panel.Refresh();
            panel.BringToFront();
            panel.Activate();
        }

        // procura atualização sozinho: 20 s depois de abrir e depois a cada 6 h
        readonly System.Windows.Forms.Timer updTimer = new System.Windows.Forms.Timer { Interval = 20000 };
        string notifiedTag;

        void AutoUpdateTick()
        {
            updTimer.Interval = 6 * 60 * 60 * 1000;
            Updater.AutoCheck(panel, tag =>
            {
                panel.ShowUpdate(tag);
                if (notifiedTag == tag) return;
                notifiedTag = tag;
                App.Log("Atualização disponível: " + tag + ". Clique em \"Atualizar\" no painel.");
                App.Notify("update", "Atualização disponível: " + tag, "Clique aqui para atualizar o LiveStore (leva poucos segundos; seu login continua salvo).");
            });
        }

        void Quit()
        {
            timer.Stop();
            tray.Visible = false;
            App.Log("Encerrando.");
            eng.Stop();
            ExitThread();
        }

        Snap Take(double elapsedSeconds = 0)
        {
            eng.PollLight();
            var s = new Snap();
            lock (eng.L)
            {
                s.Account = eng.Account; s.Lives = eng.Lives; s.LastCheck = eng.LastCheck; s.Favoritos = eng.Favoritos;
                s.Paused = eng.Paused; s.NeedLogin = eng.NeedLogin; s.LoggingIn = eng.LoggingIn;
                s.Forced = eng.Forced; s.LightMode = eng.LightMode;
                var cur = eng.Current;
                if (!s.Paused && !s.NeedLogin && !s.LoggingIn && eng.LastError == null && cur != null && eng.VideoOk)
                    sessionSeconds += elapsedSeconds;
                s.SessionCoins = (int)(sessionSeconds / 300) * 10;
                if (cur != null)
                {
                    var elapsed = DateTime.Now - eng.WatchStart;
                    s.ChannelLogin = cur.Login;
                    s.Channel = cur.Nome ?? cur.Login;
                    s.Viewers = cur.Viewers;
                    s.WatchTime = elapsed.TotalHours >= 1 ? string.Format("{0} h {1:00} min", (int)elapsed.TotalHours, elapsed.Minutes)
                        : string.Format("{0} min", Math.Max(0, (int)elapsed.TotalMinutes));
                }
                if (s.LoggingIn) SetState(s, "Aguardando login", "Aguardando você entrar na janela da Twitch", Ui.Amber, Ui.AmberDark, Ui.Amber);
                else if (s.NeedLogin) SetState(s, "Não conectado", "Não conectado. Clique em Entrar na Twitch.", Ui.Red, Ui.RedDark, Ui.Red);
                else if (s.Paused) SetState(s, "Pausado", "Pausado", Ui.Muted, Ui.Raised, Ui.Faint);
                else if (eng.LastError != null) SetState(s, "Erro", "Erro: " + eng.LastError, Ui.Red, Ui.RedDark, Ui.Red);
                else if (cur != null)
                {
                    string watching = "Assistindo " + s.Channel + " há " + s.WatchTime;
                    if (eng.VideoOk || eng.VideoT < 0)
                        SetState(s, "Assistindo", watching, Ui.Green, Ui.GreenDark, Ui.Green);
                    else
                        SetState(s, "Assistindo", watching + " · vídeo parado", Ui.Amber, Ui.AmberDark, Ui.Amber);
                }
                else if (eng.LastCheck == DateTime.MinValue) SetState(s, "Iniciando", "Iniciando…", Ui.Muted, Ui.Raised, Ui.Faint);
                else SetState(s, "Aguardando", "Nenhum parceiro ao vivo em Tibia", Ui.Amber, Ui.AmberDark, Ui.Amber);

                s.VideoText = "";
                if (cur != null)
                {
                    if (s.LightMode)
                    {
                        if (eng.VideoT < 0) s.VideoText = "conectando…";
                        else if (eng.VideoOk) s.VideoText = "vídeo ✓ · chat " + (eng.ChatOk ? "✓" : "…");
                        else s.VideoText = "vídeo sem resposta, tentando de novo";
                    }
                    else if (eng.VideoT < 0) s.VideoText = "carregando";
                    else if (eng.VideoOk) s.VideoText = "vídeo rodando";
                    else s.VideoText = "parado, recarregando";
                }
            }
            return s;
        }

        static void SetState(Snap s, string state, string details, Color tone, Color tint, Color icon)
        {
            s.State = state; s.StatusText = details;
            s.Tone = tone; s.Tint = tint; s.IconColor = icon;
        }

        void Update()
        {
            string line;
            while (App.UiLog.TryDequeue(out line)) panel.AppendLog(line);
            // no máximo 3 s por tick: depois de suspender/hibernar o PC o delta seria de horas
            double elapsedSeconds = Math.Min(sessionClock.Elapsed.TotalSeconds, 3);
            sessionClock.Restart();
            var s = Take(elapsedSeconds);
            string text = Shorten("LiveStore: " + s.StatusText, 63);
            if (tray.Text != text) tray.Text = text;
            var icon = Ico(s.IconColor);
            if (tray.Icon != icon) tray.Icon = icon;
            if (panel.Visible) panel.UpdateView(s);
            // notificações do Windows vindas do motor (conta desconectada, sem conexão, etc.)
            string[] n;
            while (App.Notices.TryDequeue(out n))
            {
                lastNoticeKind = n[0];
                tray.ShowBalloonTip(10000, n[1], n[2], n[0] == "login" ? ToolTipIcon.Warning : ToolTipIcon.Info);
            }
        }

        static string Shorten(string text, int limit)
        {
            if (text.Length <= limit) return text;
            int end = limit - 1;
            if (char.IsHighSurrogate(text[end - 1])) end--;
            return text.Substring(0, end) + "…";
        }

        Icon Ico(Color color)
        {
            Icon icon;
            if (!icons.TryGetValue(color, out icon)) { icon = MakeIcon(color); icons[color] = icon; }
            return icon;
        }

        // O ícone da bandeja mantém a marca e acrescenta um ponto para o estado.
        static Icon MakeIcon(Color status)
        {
            using (var bmp = new Bitmap(32, 32))
            {
                using (var g = Graphics.FromImage(bmp))
                using (var shape = Ui.Rounded(new Rectangle(1, 1, 30, 30), 9))
                using (var brush = new SolidBrush(Ui.Accent))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.FillPath(brush, shape);
                    using (var play = new SolidBrush(Ui.Text))
                        g.FillPolygon(play, new[] { new Point(11, 8), new Point(23, 16), new Point(11, 24) });
                    if (status.ToArgb() != Ui.Accent.ToArgb())
                    {
                        using (var ring = new SolidBrush(Ui.Background)) g.FillEllipse(ring, 17, 17, 15, 15);
                        using (var dot = new SolidBrush(status)) g.FillEllipse(dot, 19, 19, 11, 11);
                    }
                }
                return Ui.CopyIcon(bmp);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !disposed)
            {
                disposed = true;
                timer.Dispose();
                updTimer.Dispose();
                tray.Dispose();
                menu.Dispose();
                defaultItemFont.Dispose();
                menuFont.Dispose();
                panel.Dispose();
                foreach (var icon in icons.Values) icon.Dispose();
                icons.Clear();
            }
            base.Dispose(disposing);
        }
    }

    static class Ui
    {
        public static readonly Color Background = Color.FromArgb(0x0A, 0x0D, 0x12), Card = Color.FromArgb(0x13, 0x16, 0x1B);
        public static readonly Color Raised = Color.FromArgb(0x18, 0x1D, 0x27), Hover = Color.FromArgb(0x22, 0x26, 0x2F);
        public static readonly Color Alternate = Color.FromArgb(0x16, 0x1A, 0x21), Border = Color.FromArgb(0x25, 0x2B, 0x37);
        public static readonly Color Text = Color.FromArgb(0xFA, 0xFA, 0xFA), Muted = Color.FromArgb(0x94, 0x97, 0x9C), Faint = Color.FromArgb(0x61, 0x65, 0x6C);
        public static readonly Color Accent = Color.FromArgb(0x63, 0x66, 0xF1), AccentDark = Color.FromArgb(0x4F, 0x46, 0xE5);
        public static readonly Color AccentDeep = Color.FromArgb(0x31, 0x2E, 0x81), AccentLight = Color.FromArgb(0xA5, 0xB4, 0xFC);
        public static readonly Color Gold = Color.FromArgb(0xCD, 0xA3, 0x49), GoldDark = Color.FromArgb(0x8C, 0x6A, 0x1D);
        public static readonly Color Green = Color.FromArgb(0x22, 0xC5, 0x5E), GreenDark = Color.FromArgb(0x10, 0x2B, 0x21);
        public static readonly Color Amber = Color.FromArgb(0xFE, 0xC8, 0x4B), AmberDark = Color.FromArgb(0x31, 0x27, 0x15);
        public static readonly Color Red = Color.FromArgb(0xF0, 0x44, 0x38), RedDark = Color.FromArgb(0x33, 0x1A, 0x1C);
        static readonly string FontName = FindFont();

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr handle);

        static string FindFont()
        {
            string name = "Segoe UI";
            foreach (var family in FontFamily.Families)
            {
                using (family)
                    if (string.Equals(family.Name, "Inter", StringComparison.OrdinalIgnoreCase))
                        name = family.Name;
            }
            return name;
        }

        public static Font CreateFont(float size, FontStyle style)
        {
            return new Font(FontName, size, style);
        }

        public static void DarkTitleBar(IntPtr handle)
        {
            try
            {
                int enabled = 1;
                if (DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int)) != 0)
                    DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        public static int Scale(int value, float dpi)
        {
            return (int)Math.Round(value * dpi / 96f);
        }

        public static void DrawLogo(Graphics graphics, Bitmap image, Rectangle slot)
        {
            if (slot.Width <= 0 || slot.Height <= 0) return;
            float scale = Math.Min((float)slot.Width / image.Width, (float)slot.Height / image.Height);
            int width = Math.Max(1, (int)Math.Round(image.Width * scale));
            int height = Math.Max(1, (int)Math.Round(image.Height * scale));
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            var bounds = new Rectangle(slot.X + (slot.Width - width) / 2, slot.Y + (slot.Height - height) / 2, width, height);
            graphics.DrawImage(image, bounds);
        }

        public static Icon CopyIcon(Bitmap bitmap)
        {
            var handle = bitmap.GetHicon();
            try
            {
                using (var borrowed = Icon.FromHandle(handle)) return (Icon)borrowed.Clone();
            }
            finally { DestroyIcon(handle); }
        }

        public const TextFormatFlags LineText = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
        public const TextFormatFlags CenteredText = LineText | TextFormatFlags.HorizontalCenter;

        public static Label Label(string text, Color color)
        {
            return new Label { Text = text, ForeColor = color, AutoEllipsis = true, Dock = DockStyle.Fill,
                Margin = Padding.Empty, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
        }

        public static GraphicsPath Rounded(Rectangle bounds, int radius)
        {
            int d = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
            var path = new GraphicsPath();
            if (d < 2)
            {
                path.AddRectangle(bounds);
                return path;
            }
            path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    sealed class UiButton : Button
    {
        bool hovering, primary;

        public UiButton()
        {
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
            DoubleBuffered = true;
        }

        public bool Primary
        {
            get { return primary; }
            set { if (primary != value) { primary = value; Invalidate(); } }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            hovering = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hovering = false;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent == null ? Ui.Background : Parent.BackColor);
            var bounds = ClientRectangle;
            if (bounds.Width < 2 || bounds.Height < 2) return;
            bool highlight = hovering || (Focused && ShowFocusCues);
            var color = Enabled ? (primary ? (highlight ? Ui.Accent : Ui.AccentDark) : (highlight ? Ui.Hover : Ui.Raised)) : Ui.Card;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var shape = Ui.Rounded(bounds, Ui.Scale(8, e.Graphics.DpiY)))
            using (var fill = new SolidBrush(color))
                e.Graphics.FillPath(fill, shape);
            bounds.Inflate(-Ui.Scale(6, e.Graphics.DpiX), 0);
            TextRenderer.DrawText(e.Graphics, Text, Font, bounds, Enabled ? Ui.Text : Ui.Muted, Ui.CenteredText);
        }
    }

    sealed class UiPill : Label
    {
        Color tint;

        public UiPill()
        {
            Dock = DockStyle.Fill;
            UseMnemonic = false;
            DoubleBuffered = true;
        }

        public void SetTone(Color foreground, Color background)
        {
            if (ForeColor == foreground && tint == background) return;
            ForeColor = foreground;
            tint = background;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 2 || Height < 2 || Text.Length == 0) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var shape = Ui.Rounded(ClientRectangle, Height / 2))
            using (var fill = new SolidBrush(tint))
                e.Graphics.FillPath(fill, shape);
            var text = ClientRectangle;
            int inset = Math.Max(Padding.Left, Ui.Scale(8, e.Graphics.DpiX));
            text.Inflate(-inset, 0);
            TextRenderer.DrawText(e.Graphics, Text, Font, text, ForeColor, Ui.CenteredText);
        }
    }

    sealed class UiGrid : TableLayoutPanel
    {
        public bool DrawBorder;

        public UiGrid() { DoubleBuffered = true; }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (DrawBorder)
                ControlPaint.DrawBorder(e.Graphics, ClientRectangle, Ui.Border, ButtonBorderStyle.Solid);
        }
    }

    sealed class UiCoins : Label
    {
        public UiCoins()
        {
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            ForeColor = Ui.Gold;
            UseMnemonic = false;
            DoubleBuffered = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            int size = Ui.Scale(12, e.Graphics.DpiY);
            int x = Ui.Scale(2, e.Graphics.DpiX), y = (Height - size) / 2;
            int centerX = x + size / 2, centerY = y + size / 2;
            int facet = Ui.Scale(3, e.Graphics.DpiY);

            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var gold = new SolidBrush(Ui.Gold))
            using (var shadow = new SolidBrush(Ui.GoldDark))
            {
                e.Graphics.FillEllipse(gold, x, y, size, size);
                e.Graphics.FillPolygon(shadow, new[] { new Point(centerX, centerY - facet),
                    new Point(centerX + facet, centerY), new Point(centerX, centerY + facet),
                    new Point(centerX - facet, centerY) });
            }
            var bounds = ClientRectangle;
            int inset = x + size + Ui.Scale(6, e.Graphics.DpiX);
            bounds.X += inset;
            bounds.Width -= inset;
            if (bounds.Width > 0)
                TextRenderer.DrawText(e.Graphics, Text, Font, bounds, ForeColor, Ui.LineText);
        }
    }

    sealed class UiPlayback : Label
    {
        public UiPlayback()
        {
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            ForeColor = Ui.Muted;
            UseMnemonic = false;
            DoubleBuffered = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Text.Length == 0) return;
            if (Text == "vídeo ✓ · chat ✓" || Text == "vídeo ✓ · chat …")
            {
                int x = 0;
                DrawRun(e.Graphics, "vídeo ", ForeColor, ref x);
                DrawRun(e.Graphics, "✓", Ui.Green, ref x);
                DrawRun(e.Graphics, " · chat ", ForeColor, ref x);
                bool chatReady = Text.EndsWith("✓", StringComparison.Ordinal);
                DrawRun(e.Graphics, chatReady ? "✓" : "…", chatReady ? Ui.Green : Ui.Amber, ref x);
            }
            else
            {
                bool ready = Text == "vídeo rodando";
                int x = 0;
                if (ready) DrawRun(e.Graphics, "✓ ", Ui.Green, ref x);
                var bounds = new Rectangle(x, 0, Width - x, Height);
                TextRenderer.DrawText(e.Graphics, Text, Font, bounds, ready ? ForeColor : Ui.Amber, Ui.LineText);
            }
        }

        void DrawRun(Graphics graphics, string text, Color tone, ref int x)
        {
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
                TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
            int width = TextRenderer.MeasureText(graphics, text, Font, Size.Empty, flags).Width;
            TextRenderer.DrawText(graphics, text, Font, new Rectangle(x, 0, width, Height), tone, flags);
            x += width;
        }
    }

    sealed class UiListViewport : System.Windows.Forms.Panel
    {
        readonly LiveList list;

        public UiListViewport(LiveList list)
        {
            this.list = list;
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            BackColor = Ui.Card;
            DoubleBuffered = true;
            list.Dock = DockStyle.None;
            Controls.Add(list);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (list == null) return;
            int row = list.RowHeight;
            list.SetBounds(0, 0, ClientSize.Width, ClientSize.Height / row * row);
        }
    }

    sealed class LiveList : ListView
    {
        static readonly CultureInfo ViewerCulture = CultureInfo.GetCultureInfo("pt-BR");
        const int LogicalRowHeight = 28;
        readonly SolidBrush rowFill = new SolidBrush(Ui.Card), alternateFill = new SolidBrush(Ui.Alternate);
        readonly SolidBrush hoverFill = new SolidBrush(Ui.Hover), currentFill = new SolidBrush(Ui.AccentDeep);
        readonly SolidBrush selectedFill = new SolidBrush(Ui.Border), accentFill = new SolidBrush(Ui.Accent);
        readonly ImageList rowImages = new ImageList();
        readonly Bitmap rowSpacer = new Bitmap(1, LogicalRowHeight - 1);
        Control header;
        Font currentFont;
        string current;
        int hovered = -1;
        bool resizingColumns;

        public int RowHeight
        {
            get
            {
                if (IsHandleCreated && Height > 0 && Items.Count > 0)
                {
                    int height = GetItemRect(0).Height;
                    if (height > 0) return height;
                }
                return rowImages.ImageSize.Height + 1;
            }
        }

        [DllImport("user32.dll")]
        static extern bool GetClientRect(IntPtr hwnd, out Rectangle rectangle);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);

        public LiveList()
        {
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            BackColor = Ui.Card;
            ForeColor = Ui.Text;
            BorderStyle = BorderStyle.None;
            View = View.Details;
            HeaderStyle = ColumnHeaderStyle.None;
            FullRowSelect = true;
            MultiSelect = false;
            HideSelection = false;
            OwnerDraw = true;
            DoubleBuffered = true;

            rowImages.ColorDepth = ColorDepth.Depth32Bit;
            rowImages.ImageSize = rowSpacer.Size;
            rowImages.Images.Add(rowSpacer);
            SmallImageList = rowImages;

            Columns.Add("Canal");
            Columns.Add("Viewers", 70, HorizontalAlignment.Right);
            Columns.Add("Título");
            DrawSubItem += PaintCell;
            SelectedIndexChanged += (s, e) => Invalidate();
        }

        public Control CreateHeader()
        {
            // A managed header also paints the area above the reserved scrollbar space.
            header = new Label
            {
                Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Ui.Raised,
                AccessibleName = "Canal, Viewers, Título"
            };
            header.Paint += PaintHeader;
            return header;
        }

        public void ReplaceRows(List<Partner> partners, List<string> favoritos)
        {
            var selected = SelectedItems.Count == 0 ? null : (string)SelectedItems[0].Tag;
            BeginUpdate();
            try
            {
                Items.Clear();
                foreach (var partner in partners)
                {
                    var nome = (favoritos != null && favoritos.Contains(partner.Login) ? "★ " : "") + partner.Nome;
                    var item = new ListViewItem(new[] { nome, partner.Viewers.ToString("N0", ViewerCulture),
                        partner.Title }) { Tag = partner.Login };
                    Items.Add(item);
                    if (selected != null && partner.Login == selected) item.Selected = true;
                }
            }
            finally { EndUpdate(); }
            if (Parent != null) Parent.PerformLayout();
            ResizeColumns();
            if (hovered >= 0) UpdateHover(PointToClient(Cursor.Position));
        }

        public void SetCurrent(string login)
        {
            if (current == login) return;
            current = login;
            Invalidate();
        }

        protected override void OnClientSizeChanged(EventArgs e)
        {
            base.OnClientSizeChanged(e);
            ResizeColumns();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { SetWindowTheme(Handle, "DarkMode_Explorer", null); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            UpdateRowHeight();
            ResizeColumns();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            if (currentFont != null) currentFont.Dispose();
            currentFont = null;
            base.OnFontChanged(e);
            UpdateRowHeight();
            ResizeColumns();
            if (header != null) header.Invalidate();
        }

        void UpdateRowHeight()
        {
            if (rowImages == null || !IsHandleCreated) return;
            int height;
            using (var graphics = CreateGraphics())
                height = Math.Max(Ui.Scale(LogicalRowHeight, graphics.DpiY) - 1, Font.Height + Ui.Scale(8, graphics.DpiY));
            if (rowImages.ImageSize.Height == height) return;

            rowImages.Images.Clear();
            rowImages.ImageSize = new Size(1, height);
            rowImages.Images.Add(rowSpacer);
            if (Parent != null) Parent.PerformLayout();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            UpdateHover(e.Location);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            SetHovered(-1);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            UpdateHover(e.Location);
        }

        void UpdateHover(Point location)
        {
            var item = ClientRectangle.Contains(location) ? GetItemAt(location.X, location.Y) : null;
            SetHovered(item == null ? -1 : item.Index);
        }

        void SetHovered(int index)
        {
            if (hovered == index) return;
            hovered = index;
            Invalidate();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        void ResizeColumns()
        {
            if (!IsHandleCreated || Columns.Count != 3 || resizingColumns) return;

            resizingColumns = true;
            bool changed = false;
            try
            {
                // The native scrollbar can change the client width as the columns are resized.
                for (int pass = 0; pass < 3; pass++)
                {
                    Rectangle client;
                    if (!GetClientRect(Handle, out client)) break;
                    int width = client.Width;
                    // reserva sempre o espaço da barra vertical: senão, quando ela aparece depois, surge a horizontal
                    bool hasVScroll = (GetWindowLong(Handle, -16) & 0x00200000) != 0; // GWL_STYLE & WS_VSCROLL
                    if (!hasVScroll) width -= SystemInformation.VerticalScrollBarWidth;
                    width = Math.Max(0, width - 1);
                    int channel = Math.Min(12 * Font.Height, width * 29 / 100);
                    int viewers = Math.Min(6 * Font.Height, width / 5);
                    int title = width - channel - viewers;
                    if (Columns[0].Width == channel && Columns[1].Width == viewers && Columns[2].Width == title) break;

                    // Apply reductions first to avoid introducing a horizontal scrollbar.
                    if (Columns[0].Width > channel) Columns[0].Width = channel;
                    if (Columns[1].Width > viewers) Columns[1].Width = viewers;
                    if (Columns[2].Width > title) Columns[2].Width = title;
                    if (Columns[0].Width < channel) Columns[0].Width = channel;
                    if (Columns[1].Width < viewers) Columns[1].Width = viewers;
                    if (Columns[2].Width < title) Columns[2].Width = title;
                    changed = true;
                }
            }
            finally { resizingColumns = false; }
            if (changed && header != null) header.Invalidate();
        }

        void PaintHeader(object sender, PaintEventArgs e)
        {
            int x = 0;
            foreach (ColumnHeader column in Columns)
            {
                int width = column.Width;
                var bounds = new Rectangle(x, 0, width, header.ClientSize.Height);
                DrawCellText(e.Graphics, bounds, column.Text, Font, Ui.Muted, column.TextAlign == HorizontalAlignment.Right);
                x += width;
            }
            using (var divider = new Pen(Ui.Border))
                e.Graphics.DrawLine(divider, 0, header.Height - 1, header.Width, header.Height - 1);
        }

        void PaintCell(object sender, DrawListViewSubItemEventArgs e)
        {
            bool live = current != null && current == (string)e.Item.Tag;
            var fill = e.ItemIndex % 2 == 0 ? rowFill : alternateFill;
            if (e.ItemIndex == hovered) fill = hoverFill;
            if (e.Item.Selected) fill = selectedFill;
            if (live) fill = currentFill;

            var bounds = e.Bounds;
            bounds.Width = e.Header.Width;
            e.Graphics.FillRectangle(fill, bounds);
            if (live && e.ColumnIndex == 0)
                e.Graphics.FillRectangle(accentFill, bounds.X, bounds.Y, Ui.Scale(3, e.Graphics.DpiX), bounds.Height);
            if (live && e.Item.Selected)
                e.Graphics.FillRectangle(accentFill, bounds.X, bounds.Bottom - 1, bounds.Width, 1);

            if (live && currentFont == null) currentFont = new Font(Font, FontStyle.Bold);
            DrawCellText(e.Graphics, bounds, e.SubItem.Text, live ? currentFont : Font,
                live && e.ColumnIndex == 0 ? Ui.AccentLight : Ui.Text, e.Header.TextAlign == HorizontalAlignment.Right);
        }

        static void DrawCellText(Graphics graphics, Rectangle bounds, string text, Font font, Color color, bool right)
        {
            bounds.Inflate(-Ui.Scale(9, graphics.DpiX), 0);
            if (bounds.Width < 1) return;
            TextRenderer.DrawText(graphics, text, font, bounds, color,
                Ui.LineText | (right ? TextFormatFlags.Right : TextFormatFlags.Left));
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                rowImages.Dispose();
                rowSpacer.Dispose();
                rowFill.Dispose();
                alternateFill.Dispose();
                hoverFill.Dispose();
                currentFill.Dispose();
                selectedFill.Dispose();
                accentFill.Dispose();
                if (currentFont != null) currentFont.Dispose();
                currentFont = null;
            }
        }
    }

    sealed class UiMenuRenderer : ToolStripProfessionalRenderer
    {
        public UiMenuRenderer() : base(new UiMenuColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Ui.Text : Ui.Muted;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var box = e.ImageRectangle;
            int x = box.Left + box.Width / 2, y = box.Top + box.Height / 2;
            int step = Math.Max(2, box.Height / 5);
            using (var pen = new Pen(Ui.Accent, Math.Max(2, box.Height / 8)))
                e.Graphics.DrawLines(pen, new[] { new Point(x - step, y), new Point(x - 1, y + step - 1), new Point(x + step + 1, y - step) });
        }
    }

    sealed class UiMenuColors : ProfessionalColorTable
    {
        public UiMenuColors() { UseSystemColors = false; }
        public override Color ToolStripDropDownBackground { get { return Ui.Card; } }
        public override Color ImageMarginGradientBegin { get { return Ui.Card; } }
        public override Color ImageMarginGradientMiddle { get { return Ui.Card; } }
        public override Color ImageMarginGradientEnd { get { return Ui.Card; } }
        public override Color MenuBorder { get { return Ui.Border; } }
        public override Color MenuItemBorder { get { return Ui.Border; } }
        public override Color MenuItemSelected { get { return Ui.Hover; } }
        public override Color SeparatorDark { get { return Ui.Border; } }
        public override Color SeparatorLight { get { return Ui.Card; } }
    }

    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        public const string ShowEventName = @"Local\LiveStore_ShowPanel";

        [STAThread]
        static void Main(string[] args)
        {
            var wi = Array.IndexOf(args, "--wait-pid");
            int oldPid;
            if (wi >= 0 && wi + 1 < args.Length && int.TryParse(args[wi + 1], out oldPid))
            {
                try { Process.GetProcessById(oldPid).WaitForExit(20000); } catch { }
            }
            Updater.CleanupOld();
            if (args.Contains("--atualizado"))
                App.Notify("info", "LiveStore atualizado", "Agora você está na v" + Updater.Version + ". Tudo continua rodando normalmente.");

            bool created;
            using (var mtx = new Mutex(true, @"Local\LiveStore_SingleInstance", out created))
            {
                if (!created)
                {
                    // já existe um LiveStore rodando: pede para ele abrir o painel e sai
                    try { using (var ev = EventWaitHandle.OpenExisting(ShowEventName)) ev.Set(); }
                    catch { MessageBox.Show("O LiveStore já está rodando (ícone perto do relógio).", "LiveStore"); }
                    return;
                }
                var marker = Path.Combine(App.Data, ".iniciado");
                Directory.CreateDirectory(App.Data);
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                ServicePointManager.DefaultConnectionLimit = 8; // padrão do .NET é 2 por host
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
