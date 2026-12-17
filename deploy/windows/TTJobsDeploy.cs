using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace TTJobsDeploy
{
    internal static class Program
    {
        private const string RepoUrl = "https://github.com/meomeohuhu/ttjobsweb.git";
        private const string ComposeFile = "docker-compose.images.yml";
        private const string DockerUser = "thinhdevpa";
        private const string ImageTag = "1.0.0";

        private const string UrlMinGit = "https://github.com/git-for-windows/git/releases/download/v2.56.1.windows.2/MinGit-2.56.1.2-64-bit.zip";
        private const string UrlJdk17 = "https://api.adoptium.net/v3/binary/latest/17/ga/windows/x64/jdk/hotspot/normal/eclipse?project=jdk";
        private const string UrlNode20 = "https://nodejs.org/dist/v20.20.2/node-v20.20.2-win-x64.zip";
        private const string UrlPostgres16 = "https://get.enterprisedb.com/postgresql/postgresql-16.6-1-windows-x64-binaries.zip";
        private const string UrlUv = "https://github.com/astral-sh/uv/releases/latest/download/uv-x86_64-pc-windows-msvc.zip";
        private const string UrlCloudflared = "https://github.com/cloudflare/cloudflared/releases/latest/download/cloudflared-windows-amd64.exe";

        private const string UrlKaggleMatcherZip = "https://www.kaggle.com/code/out/316163702?path=cv-job-matching%2Fcv-job-matcher.zip";
        private const string UrlKaggleCvJdBase = "https://www.kaggle.com/code/out/318658513?path=ttjobs-matching-model%2F";
        private static readonly string[] CvJdFiles = {
            "config.json", "label_mapping.json", "model.safetensors",
            "tokenizer.json", "tokenizer_config.json", "training_args.bin", "training_metadata.json"
        };

        private static int Main(string[] args)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;
            Console.OutputEncoding = Encoding.UTF8;
            Console.InputEncoding = Encoding.UTF8;
            Console.Title = "TTJobs - All-In-One Setup & Launcher";

            string baseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            string repoDir = ResolveRepoDir(baseDir);

            if (args.Length > 0)
            {
                string cmd = args[0].Trim().ToLowerInvariant();
                if (cmd == "--check") return RunSelfCheck(baseDir, repoDir);
                if (cmd == "--docker") return DeployDocker(baseDir, repoDir, interactive: false);
                if (cmd == "--portable") return DeployPortable(baseDir, repoDir, interactive: false);
                if (cmd == "--tunnel") return StartTunnel(baseDir);
                if (cmd == "stop" || cmd == "down") return StopAll(baseDir, repoDir);
                if (cmd == "status" || cmd == "ps") return RunComposeCommand(repoDir, "ps");
            }

            return RunMenu(baseDir, repoDir);
        }

        private static int RunMenu(string baseDir, string repoDir)
        {
            while (true)
            {
                Console.WriteLine();
                Console.WriteLine("=====================================================================");
                Console.WriteLine("  TTJOBS - TRINH CAI DAT & KHOI CHAY TU DONG (ALL-IN-ONE)");
                Console.WriteLine("=====================================================================");
                Console.WriteLine("  Thu muc cai dat : " + baseDir);
                Console.WriteLine("  Thu muc ma nguon: " + repoDir);
                Console.WriteLine("---------------------------------------------------------------------");
                Console.WriteLine("  [1] Cai & Chay bang Docker (Nhanh nhat - can may ho tro Docker/WSL2)");
                Console.WriteLine("  [2] Cai & Chay Portable KHONG CAN DOCKER (Chay moi may Windows)");
                Console.WriteLine("  [3] Bat Link Cong Khai HTTPS ra Internet (Cloudflare Tunnel)");
                Console.WriteLine("  [4] Xem trang thai Docker container (ps)");
                Console.WriteLine("  [5] Dung toan bo he thong (Docker / Portable Postgres)");
                Console.WriteLine("  [0] Thoat");
                Console.Write("Chon che do [2]: ");

                string choice = (Console.ReadLine() ?? "").Trim();
                if (string.IsNullOrEmpty(choice)) choice = "2";

                if (choice == "0") return 0;
                if (choice == "1") { DeployDocker(baseDir, repoDir, true); Pause(); }
                else if (choice == "2") { DeployPortable(baseDir, repoDir, true); Pause(); }
                else if (choice == "3") { StartTunnel(baseDir); Pause(); }
                else if (choice == "4") { RunComposeCommand(repoDir, "ps"); Pause(); }
                else if (choice == "5") { StopAll(baseDir, repoDir); Pause(); }
                else Console.WriteLine("Lua chon khong hop le.");
            }
        }

        private static string ResolveRepoDir(string baseDir)
        {
            return File.Exists(Path.Combine(baseDir, ComposeFile)) ? baseDir : Path.Combine(baseDir, "ttjobsweb");
        }

        private static int RunSelfCheck(string baseDir, string repoDir)
        {
            Console.WriteLine("SELF_CHECK_OK");
            Console.WriteLine("BaseDir: " + baseDir);
            Console.WriteLine("RepoDir: " + repoDir);
            Console.WriteLine("Docker: " + (FindDockerExe() ?? "NOT_FOUND"));
            Console.WriteLine("Port5432Open: " + IsPortListening(5432));
            Console.WriteLine("Port8080Open: " + IsPortListening(8080));
            Console.WriteLine("Port5173Open: " + IsPortListening(5173));
            Console.WriteLine("Port8081Open: " + IsPortListening(8081));
            Console.WriteLine("SecretSampleLen: " + GenerateSecret(64).Length);
            return 0;
        }

        // =====================================================================
        // MODE 1: DOCKER DEPLOY
        // =====================================================================
        private static int DeployDocker(string baseDir, string repoDir, bool interactive)
        {
            Console.WriteLine("\n[1/6] Kiem tra Git...");
            string gitExe = EnsureGitPortableOrSystem(baseDir);
            if (gitExe == null) return 1;
            Console.WriteLine("  -> Git OK: " + gitExe);

            Console.WriteLine("\n[2/6] Kiem tra Docker Desktop...");
            string dockerExe = EnsureDockerRunning();
            if (dockerExe == null)
            {
                Console.WriteLine("\n[GOI Y] Neu may nay khong bat duoc Docker/Virtual Machine Platform, hay chon muc [2] Portable!");
                return 1;
            }
            Console.WriteLine("  -> Docker san sang: " + dockerExe);

            Console.WriteLine("\n[3/6] Tai / Cap nhat ma nguon ttjobsweb...");
            if (CloneOrUpdateRepo(gitExe, repoDir, withSubmodules: false) != 0) return 1;

            Console.WriteLine("\n[4/6] Cau hinh .env (Docker)...");
            Dictionary<string, string> custom = CollectOptionalSecrets(baseDir, Path.Combine(repoDir, ".env"), interactive);
            EnsureDockerEnvFile(repoDir, custom);

            Console.WriteLine("\n[5/6] Keo 3 image Docker (backend, frontend, ai kem 2 model Kaggle)...");
            if (RunProcess(dockerExe, "compose -f " + ComposeFile + " pull", repoDir, true) != 0) return 1;

            Console.WriteLine("\n[6/6] Khoi chay container...");
            if (RunProcess(dockerExe, "compose -f " + ComposeFile + " up -d", repoDir, true) != 0) return 1;

            Console.WriteLine("\nDang cho http://localhost:8081 san sang (toi da 120s)...");
            bool ready = WaitForHttp("http://localhost:8081", 120);
            RunProcess(dockerExe, "compose -f " + ComposeFile + " ps", repoDir, true);

            Console.WriteLine("\n=====================================================================");
            Console.WriteLine(ready ? "  HOAN TAT DOCKER! WEB DA SAN SANG!" : "  DA BAT CONTAINER (cho them vai giay)");
            Console.WriteLine("  Web App : http://localhost:8081");
            Console.WriteLine("  pgAdmin : http://localhost:5051");
            Console.WriteLine("=====================================================================");
            OpenBrowser("http://localhost:8081");
            return 0;
        }

        // =====================================================================
        // MODE 2: PORTABLE ZERO-DOCKER DEPLOY
        // =====================================================================
        private static int DeployPortable(string baseDir, string repoDir, bool interactive)
        {
            string toolsDir = Path.Combine(baseDir, "tools");
            Directory.CreateDirectory(toolsDir);

            Console.WriteLine("\n[1/8] Kiem tra & Tai cong cu Portable (Git, JDK 17, Node 20, PostgreSQL 16, uv)...");
            string gitExe = EnsureGitPortableOrSystem(baseDir);
            string jdkHome = EnsurePortableTool(toolsDir, "jdk", UrlJdk17, "bin\\javac.exe");
            string nodeHome = EnsurePortableTool(toolsDir, "node", UrlNode20, "node.exe");
            string pgHome = EnsurePortableTool(toolsDir, "pg", UrlPostgres16, "bin\\psql.exe");
            string uvHome = EnsurePortableTool(toolsDir, "uv", UrlUv, "uv.exe");

            if (gitExe == null || jdkHome == null || nodeHome == null || pgHome == null || uvHome == null)
            {
                Console.WriteLine("[LOI] Thieu cong cu Portable. Kiem tra ket noi mang va thu lai.");
                return 1;
            }
            string uvExe = FindFileRecursive(uvHome, "uv.exe");
            string gitCmdDir = Path.GetDirectoryName(gitExe);
            string javaBin = Path.Combine(jdkHome, "bin");
            string pgBin = Path.Combine(pgHome, "bin");

            Environment.SetEnvironmentVariable("JAVA_HOME", jdkHome);
            string fullPath = gitCmdDir + ";" + javaBin + ";" + nodeHome + ";" + pgBin + ";" + Path.GetDirectoryName(uvExe) + ";" + (Environment.GetEnvironmentVariable("PATH") ?? "");
            Environment.SetEnvironmentVariable("PATH", fullPath);
            Console.WriteLine("  -> Da san sang toan bo Toolchain trong: " + toolsDir);

            Console.WriteLine("\n[2/8] Tai / Cap nhat ma nguon ttjobsweb (kem submodule frontend)...");
            if (CloneOrUpdateRepo(gitExe, repoDir, withSubmodules: true) != 0) return 1;

            Console.WriteLine("\n[3/8] Khoi tao & Khoi chay PostgreSQL 16 (cong 5432, db=ttjobs)...");
            if (!EnsurePortablePostgres(baseDir, pgBin)) return 1;

            Console.WriteLine("\n[4/8] Cai dat Python 3.11 + PyTorch + tai 2 model AI tu Kaggle...");
            string venvPython = EnsurePortableAi(baseDir, repoDir, uvExe);
            if (venvPython == null) return 1;

            Console.WriteLine("\n[5/8] Cau hinh application-secret.properties & Frontend dependencies...");
            string secretPath = Path.Combine(repoDir, "backend", "src", "main", "resources", "application-secret.properties");
            Dictionary<string, string> custom = CollectOptionalSecrets(baseDir, secretPath, interactive);
            EnsureBackendSecretFile(secretPath, custom);

            string feDir = Path.Combine(repoDir, "frontend");
            if (!Directory.Exists(Path.Combine(feDir, "node_modules", "@esbuild", "win32-x64"))
                || !File.Exists(Path.Combine(feDir, "node_modules", "vite", "bin", "vite.js")))
            {
                Console.WriteLine("  -> Dang cai npm dependencies cho Frontend...");
                if (RunCmd("npm ci", feDir, streamOutput: true) != 0)
                {
                    Console.WriteLine("[CANH BAO] npm ci gap loi, thu npm install...");
                    RunCmd("npm install --no-audit --no-fund", feDir, streamOutput: true);
                }
            }

            Console.WriteLine("\n[6/8] Khoi chay AI Service (cong 8000)...");
            if (!IsPortListening(8000))
            {
                LaunchBatchWindow(baseDir, "start-ai.bat", "TTJobs AI Service (8000)",
                    "@echo off\r\n" +
                    "cd /d \"" + Path.Combine(repoDir, "ai-service") + "\"\r\n" +
                    "set \"MATCHER_MODEL_DIR=" + Path.Combine(repoDir, "ai-service", "cv-job-matcher") + "\"\r\n" +
                    "set \"CATEGORY_MODEL_DIR=" + Path.Combine(repoDir, "ai-service", "models", "category-classifier") + "\"\r\n" +
                    "set \"MATCH_CLASSIFIER_MODEL_DIR=" + Path.Combine(repoDir, "ai-service", "models", "cv-jd-matcher") + "\"\r\n" +
                    "\"" + venvPython + "\" -m uvicorn app:app --host 0.0.0.0 --port 8000\r\n");
            }

            Console.WriteLine("\n[7/8] Khoi chay Spring Boot Backend (cong 8080)...");
            if (!IsPortListening(8080))
            {
                LaunchBatchWindow(baseDir, "start-backend.bat", "TTJobs Backend (8080)",
                    "@echo off\r\n" +
                    "set \"JAVA_HOME=" + jdkHome + "\"\r\n" +
                    "set \"PATH=" + gitCmdDir + ";" + javaBin + ";" + nodeHome + ";" + pgBin + ";%PATH%\"\r\n" +
                    "cd /d \"" + Path.Combine(repoDir, "backend") + "\"\r\n" +
                    "call mvnw.cmd spring-boot:run\r\n");
            }

            Console.WriteLine("\n[8/8] Khoi chay React Frontend (cong 5173)...");
            if (!IsPortListening(5173))
            {
                LaunchBatchWindow(baseDir, "start-frontend.bat", "TTJobs Frontend (5173)",
                    "@echo off\r\n" +
                    "set \"PATH=" + nodeHome + ";%PATH%\"\r\n" +
                    "cd /d \"" + feDir + "\"\r\n" +
                    "call npm run dev\r\n");
            }

            WritePortableHelperBats(baseDir, pgBin);
            Console.WriteLine("\nDang cho AI (8000), Backend (8080) va Frontend (5173) khoi dong (lan dau co the mat 30-90s)...");
            WaitForPort(8000, 90);
            WaitForPort(5173, 60);
            bool backendUp = WaitForPort(8080, 120);

            Console.WriteLine("\n=====================================================================");
            Console.WriteLine(backendUp ? "  HOAN TAT! TOAN BO TTJOBS PORTABLE DA CHAY!" : "  DA MO CUA SO CHAY (Backend dang tiep tuc nap...)");
            Console.WriteLine("  Web App : http://localhost:5173");
            Console.WriteLine("  API     : http://localhost:8080");
            Console.WriteLine("  AI      : http://localhost:8000/health");
            Console.WriteLine("  DB      : PostgreSQL localhost:5432 (db=ttjobs, user=postgres, pass=admin)");
            Console.WriteLine("  Lenh nhanh: " + Path.Combine(baseDir, "start-all.bat"));
            Console.WriteLine("=====================================================================");
            OpenBrowser("http://localhost:5173");
            return 0;
        }

        // =====================================================================
        // MODE 3: CLOUDFLARE PUBLIC HTTPS TUNNEL
        // =====================================================================
        private static int StartTunnel(string baseDir)
        {
            int targetPort = IsPortListening(8081) ? 8081 : 5173;
            if (!IsPortListening(targetPort))
            {
                Console.WriteLine("[CANH BAO] Chua thay Web dang chay tren cong 8081 (Docker) hay 5173 (Portable).");
                Console.WriteLine("Hay chay che do [1] hoac [2] truoc roi bat Tunnel!");
                return 1;
            }

            string cfDir = Path.Combine(baseDir, "tools", "cloudflared");
            Directory.CreateDirectory(cfDir);
            string cfExe = Path.Combine(cfDir, "cloudflared.exe");
            if (!File.Exists(cfExe))
            {
                Console.WriteLine("Dang tai cloudflared.exe...");
                DownloadFile(UrlCloudflared, cfExe);
            }

            LaunchBatchWindow(baseDir, "start-tunnel.bat", "TTJobs Public HTTPS Tunnel",
                "@echo off\r\n" +
                "echo Dang mo link HTTPS cong khai cho http://localhost:" + targetPort + "...\r\n" +
                "\"" + cfExe + "\" tunnel --url http://localhost:" + targetPort + " --no-autoupdate\r\n" +
                "pause\r\n");
            Console.WriteLine("Da mo cua so Cloudflare Tunnel cho cong " + targetPort + "!");
            Console.WriteLine("Hay copy link https://...trycloudflare.com trong cua so moi mo de truy cap tu dien thoai/may khac.");
            return 0;
        }

        private static int StopAll(string baseDir, string repoDir)
        {
            if (File.Exists(Path.Combine(repoDir, ComposeFile)) && FindDockerExe() != null)
            {
                RunComposeCommand(repoDir, "down");
            }
            string pgCtl = FindFileRecursive(Path.Combine(baseDir, "tools", "pg"), "pg_ctl.exe");
            string pgData = Path.Combine(baseDir, "pg-data");
            if (pgCtl != null && Directory.Exists(pgData))
            {
                RunProcess(pgCtl, "-D \"" + pgData + "\" stop", baseDir, true);
            }
            Console.WriteLine("Da gui lenh dung he thong.");
            return 0;
        }

        // =====================================================================
        // HELPERS
        // =====================================================================
        private static string EnsureGitPortableOrSystem(string baseDir)
        {
            string sysGit = FindExecutable("git.exe", new[] {
                @"C:\Program Files\Git\cmd\git.exe",
                @"C:\Program Files (x86)\Git\cmd\git.exe"
            });
            if (sysGit != null) return sysGit;

            string gitHome = EnsurePortableTool(Path.Combine(baseDir, "tools"), "git", UrlMinGit, "cmd\\git.exe");
            return gitHome == null ? null : Path.Combine(gitHome, "cmd", "git.exe");
        }

        private static string EnsurePortableTool(string toolsDir, string name, string url, string markerRelative)
        {
            string targetDir = Path.Combine(toolsDir, name);
            string found = FindFolderWithMarker(targetDir, markerRelative);
            if (found != null) return found;

            Directory.CreateDirectory(targetDir);
            string zipPath = Path.Combine(toolsDir, name + ".zip");
            Console.WriteLine("  -> Dang tai " + name + "...");
            DownloadFile(url, zipPath);
            Console.WriteLine("  -> Dang giai nen " + name + "...");
            ZipFile.ExtractToDirectory(zipPath, targetDir);
            try { File.Delete(zipPath); } catch { }

            return FindFolderWithMarker(targetDir, markerRelative);
        }

        private static string FindFolderWithMarker(string rootDir, string markerRelative)
        {
            if (!Directory.Exists(rootDir)) return null;
            if (File.Exists(Path.Combine(rootDir, markerRelative))) return rootDir;
            foreach (string sub in Directory.GetDirectories(rootDir))
            {
                if (File.Exists(Path.Combine(sub, markerRelative))) return sub;
                foreach (string sub2 in Directory.GetDirectories(sub))
                {
                    if (File.Exists(Path.Combine(sub2, markerRelative))) return sub2;
                }
            }
            return null;
        }

        private static string FindFileRecursive(string rootDir, string fileName)
        {
            if (!Directory.Exists(rootDir)) return null;
            try
            {
                string[] hits = Directory.GetFiles(rootDir, fileName, SearchOption.AllDirectories);
                return hits.Length > 0 ? hits[0] : null;
            }
            catch { return null; }
        }

        private static int CloneOrUpdateRepo(string gitExe, string repoDir, bool withSubmodules)
        {
            if (!Directory.Exists(repoDir) || !Directory.Exists(Path.Combine(repoDir, ".git")))
            {
                string parent = Path.GetDirectoryName(repoDir);
                if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
                string subFlag = withSubmodules ? "--recurse-submodules " : "";
                return RunProcess(gitExe, "clone " + subFlag + "\"" + RepoUrl + "\" \"" + repoDir + "\"", parent, true);
            }
            int code = RunProcess(gitExe, "-C \"" + repoDir + "\" pull --ff-only origin main", repoDir, true);
            if (withSubmodules)
            {
                RunProcess(gitExe, "-C \"" + repoDir + "\" submodule update --init --recursive", repoDir, true);
            }
            return code == 0 ? 0 : 0; // Continue on dirty working tree warning
        }

        private static bool EnsurePortablePostgres(string baseDir, string pgBin)
        {
            string psql = Path.Combine(pgBin, "psql.exe");
            string pgData = Path.Combine(baseDir, "pg-data");
            string pgLog = Path.Combine(baseDir, "postgres.log");

            if (!IsPortListening(5432))
            {
                if (!Directory.Exists(Path.Combine(pgData, "base")))
                {
                    Directory.CreateDirectory(pgData);
                    Console.WriteLine("  -> Khoi tao du lieu PostgreSQL tai " + pgData + "...");
                    if (RunProcess(Path.Combine(pgBin, "initdb.exe"), "-D \"" + pgData + "\" -U postgres -A trust --encoding=UTF8 --locale=C", baseDir, true) != 0)
                        return false;
                }
                Console.WriteLine("  -> Dang khoi dong PostgreSQL 16 (port 5432)...");
                if (RunProcess(Path.Combine(pgBin, "pg_ctl.exe"), "-D \"" + pgData + "\" -l \"" + pgLog + "\" -o \"-p 5432\" start", baseDir, true) != 0)
                    return false;
                WaitForPort(5432, 20);
            }
            else
            {
                Console.WriteLine("  -> PostgreSQL da chay san tren cong 5432.");
            }

            Environment.SetEnvironmentVariable("PGPASSWORD", "admin");
            RunProcess(psql, "-U postgres -h localhost -p 5432 -c \"ALTER USER postgres WITH PASSWORD 'admin';\"", baseDir, false);
            int exists = RunProcess(psql, "-U postgres -h localhost -p 5432 -d ttjobs -c \"SELECT 1;\"", baseDir, false);
            if (exists != 0)
            {
                Console.WriteLine("  -> Dang tao database 'ttjobs'...");
                RunProcess(Path.Combine(pgBin, "createdb.exe"), "-U postgres -h localhost -p 5432 ttjobs", baseDir, true);
            }
            return true;
        }

        private static string EnsurePortableAi(string baseDir, string repoDir, string uvExe)
        {
            string venvDir = Path.Combine(baseDir, "ai-venv");
            string venvPy = Path.Combine(venvDir, "Scripts", "python.exe");
            string aiDir = Path.Combine(repoDir, "ai-service");

            if (!File.Exists(venvPy))
            {
                Console.WriteLine("  -> Dang cai Python 3.11 va tao ai-venv (co the mat 1-2 phut)...");
                if (RunProcess(uvExe, "python install 3.11", baseDir, true) != 0) return null;
                if (RunProcess(uvExe, "venv \"" + venvDir + "\" --python 3.11", baseDir, true) != 0) return null;
            }

            int hasDeps = RunProcess(venvPy, "-c \"import fastapi, uvicorn, torch, transformers, sentence_transformers\"", aiDir, false);
            if (hasDeps != 0)
            {
                Console.WriteLine("  -> Dang cai thu vien AI (fastapi, torch, transformers, sentence-transformers)...");
                if (RunProcess(uvExe, "pip install --python \"" + venvPy + "\" -r \"" + Path.Combine(aiDir, "requirements.txt") + "\" numpy==1.26.4", aiDir, true) != 0)
                    return null;
            }

            string matcherDir = Path.Combine(aiDir, "cv-job-matcher");
            if (!File.Exists(Path.Combine(matcherDir, "model.safetensors")))
            {
                Directory.CreateDirectory(matcherDir);
                string mZip = Path.Combine(baseDir, "cv-job-matcher.zip");
                Console.WriteLine("  -> Dang tai model fine-tuned cv-job-matcher (~339 MB) tu Kaggle...");
                DownloadFile(UrlKaggleMatcherZip, mZip);
                ZipFile.ExtractToDirectory(mZip, matcherDir);
                try { File.Delete(mZip); } catch { }
            }

            string cvJdDir = Path.Combine(aiDir, "models", "cv-jd-matcher");
            if (!File.Exists(Path.Combine(cvJdDir, "model.safetensors")))
            {
                Directory.CreateDirectory(cvJdDir);
                Console.WriteLine("  -> Dang tai model DistilBERT cv-jd-matcher (~544 MB) tu Kaggle...");
                foreach (string f in CvJdFiles)
                {
                    DownloadFile(UrlKaggleCvJdBase + Uri.EscapeDataString(f), Path.Combine(cvJdDir, f));
                }
            }
            return venvPy;
        }

        private static Dictionary<string, string> CollectOptionalSecrets(string baseDir, string existingTarget, bool interactive)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string sidecar = Path.Combine(baseDir, "ttjobs-secrets.env");
            if (File.Exists(sidecar))
            {
                foreach (string line in File.ReadAllLines(sidecar, Encoding.UTF8))
                {
                    string t = line.Trim();
                    if (t.StartsWith("#") || !t.Contains("=")) continue;
                    int eq = t.IndexOf('=');
                    dict[t.Substring(0, eq).Trim()] = t.Substring(eq + 1).Trim();
                }
                Console.WriteLine("  -> Da nap cau hinh tu ttjobs-secrets.env.");
                return dict;
            }

            if (!interactive || File.Exists(existingTarget)) return dict;

            Console.WriteLine("  [Tuy chon - Bam Enter de bo qua neu chua can gui mail / upload anh]");
            Console.Write("  Gmail gui mail (bo trong de tat): ");
            string gmail = (Console.ReadLine() ?? "").Trim();
            if (!string.IsNullOrEmpty(gmail))
            {
                Console.Write("  Gmail App Password (16 ky tu): ");
                string gpass = (Console.ReadLine() ?? "").Trim().Replace(" ", "");
                dict["TTJOBS_EMAIL_ENABLED"] = "true";
                dict["SPRING_MAIL_USERNAME"] = gmail;
                dict["SPRING_MAIL_PASSWORD"] = gpass;
            }

            Console.Write("  Cloudinary Cloud Name (bo trong de bo qua): ");
            string cname = (Console.ReadLine() ?? "").Trim();
            if (!string.IsNullOrEmpty(cname))
            {
                Console.Write("  Cloudinary API Key: ");
                string ckey = (Console.ReadLine() ?? "").Trim();
                Console.Write("  Cloudinary API Secret: ");
                string csec = (Console.ReadLine() ?? "").Trim();
                dict["CLOUDINARY_CLOUD_NAME"] = cname;
                dict["CLOUDINARY_API_KEY"] = ckey;
                dict["CLOUDINARY_API_SECRET"] = csec;
            }
            return dict;
        }

        private static string GetOrDefault(Dictionary<string, string> d, string k, string def)
        {
            string v;
            return d != null && d.TryGetValue(k, out v) ? v : def;
        }

        private static void EnsureDockerEnvFile(string repoDir, Dictionary<string, string> custom)
        {
            string envPath = Path.Combine(repoDir, ".env");
            if (File.Exists(envPath)) { Console.WriteLine("  -> Giu nguyen .env hien co."); return; }

            var sb = new StringBuilder();
            sb.AppendLine("DOCKER_USER=" + DockerUser);
            sb.AppendLine("IMAGE_TAG=" + ImageTag);
            sb.AppendLine("TTJOBS_PUBLIC_URL=http://localhost:8081");
            sb.AppendLine("TTJOBS_APP_BASE_URL=http://localhost:8081");
            sb.AppendLine("TTJOBS_CORS_ALLOWED_ORIGINS=http://localhost:8081,http://127.0.0.1:8081");
            sb.AppendLine("VITE_ENABLE_DEMO_FALLBACK=false");
            sb.AppendLine("POSTGRES_DB=ttjobs");
            sb.AppendLine("POSTGRES_USER=ttjobs");
            sb.AppendLine("POSTGRES_PASSWORD=" + GenerateSecret(24));
            sb.AppendLine("JWT_SECRET=" + GenerateSecret(64));
            sb.AppendLine("SPRING_DATA_REDIS_HOST=redis");
            sb.AppendLine("SPRING_DATA_REDIS_PORT=6379");
            sb.AppendLine("SPRING_DATA_REDIS_PASSWORD=");
            sb.AppendLine("TTJOBS_REALTIME_REDIS_ENABLED=true");
            sb.AppendLine("TTJOBS_REALTIME_REDIS_CHANNEL=ttjobs:realtime");
            sb.AppendLine("CATEGORY_MODEL_DIR=/app/models/category-classifier");
            sb.AppendLine("MATCH_CLASSIFIER_MODEL_DIR=/app/models/cv-jd-matcher");
            sb.AppendLine("MATCHER_MODEL_DIR=/app/cv-job-matcher");
            sb.AppendLine("TTJOBS_AI_BASE_URL=http://ai-service:8000");
            sb.AppendLine("LLM_API_URL=");
            sb.AppendLine("LLM_API_KEY=");
            sb.AppendLine("LLM_MODEL=gpt-4o-mini");
            sb.AppendLine("TTJOBS_EMAIL_ENABLED=" + GetOrDefault(custom, "TTJOBS_EMAIL_ENABLED", "false"));
            sb.AppendLine("TTJOBS_EMAIL_FROM=" + GetOrDefault(custom, "SPRING_MAIL_USERNAME", "no-reply@ttjobs.local"));
            sb.AppendLine("SPRING_MAIL_HOST=smtp.gmail.com");
            sb.AppendLine("SPRING_MAIL_PORT=587");
            sb.AppendLine("SPRING_MAIL_USERNAME=" + GetOrDefault(custom, "SPRING_MAIL_USERNAME", ""));
            sb.AppendLine("SPRING_MAIL_PASSWORD=" + GetOrDefault(custom, "SPRING_MAIL_PASSWORD", ""));
            sb.AppendLine("SPRING_MAIL_SMTP_AUTH=true");
            sb.AppendLine("SPRING_MAIL_STARTTLS_ENABLE=true");
            sb.AppendLine("CLOUDINARY_CLOUD_NAME=" + GetOrDefault(custom, "CLOUDINARY_CLOUD_NAME", ""));
            sb.AppendLine("CLOUDINARY_API_KEY=" + GetOrDefault(custom, "CLOUDINARY_API_KEY", ""));
            sb.AppendLine("CLOUDINARY_API_SECRET=" + GetOrDefault(custom, "CLOUDINARY_API_SECRET", ""));
            sb.AppendLine("PGADMIN_DEFAULT_EMAIL=admin@ttjobs.local");
            sb.AppendLine("PGADMIN_DEFAULT_PASSWORD=" + GenerateSecret(20));
            File.WriteAllText(envPath, sb.ToString(), new UTF8Encoding(false));
            Console.WriteLine("  -> Da tao file .env moi.");
        }

        private static void EnsureBackendSecretFile(string secretPath, Dictionary<string, string> custom)
        {
            if (File.Exists(secretPath)) { Console.WriteLine("  -> Giu nguyen application-secret.properties hien co."); return; }

            Directory.CreateDirectory(Path.GetDirectoryName(secretPath));
            var sb = new StringBuilder();
            sb.AppendLine("# Local development secret configuration (gitignored)");
            sb.AppendLine("jwt.secret=" + GenerateSecret(64));
            if (GetOrDefault(custom, "TTJOBS_EMAIL_ENABLED", "false") == "true")
            {
                string guser = GetOrDefault(custom, "SPRING_MAIL_USERNAME", "");
                sb.AppendLine("ttjobs.email.enabled=true");
                sb.AppendLine("ttjobs.email.from=" + guser);
                sb.AppendLine("spring.mail.host=smtp.gmail.com");
                sb.AppendLine("spring.mail.port=587");
                sb.AppendLine("spring.mail.username=" + guser);
                sb.AppendLine("spring.mail.password=" + GetOrDefault(custom, "SPRING_MAIL_PASSWORD", ""));
                sb.AppendLine("spring.mail.properties.mail.smtp.auth=true");
                sb.AppendLine("spring.mail.properties.mail.smtp.starttls.enable=true");
            }
            string cname = GetOrDefault(custom, "CLOUDINARY_CLOUD_NAME", "");
            if (!string.IsNullOrEmpty(cname))
            {
                sb.AppendLine("cloudinary.cloud-name=" + cname);
                sb.AppendLine("cloudinary.api-key=" + GetOrDefault(custom, "CLOUDINARY_API_KEY", ""));
                sb.AppendLine("cloudinary.api-secret=" + GetOrDefault(custom, "CLOUDINARY_API_SECRET", ""));
            }
            File.WriteAllText(secretPath, sb.ToString(), new UTF8Encoding(false));
            Console.WriteLine("  -> Da tao application-secret.properties.");
        }

        private static void WritePortableHelperBats(string baseDir, string pgBin)
        {
            string pgData = Path.Combine(baseDir, "pg-data");
            string pgLog = Path.Combine(baseDir, "postgres.log");
            string pgCtl = Path.Combine(pgBin, "pg_ctl.exe");
            File.WriteAllText(Path.Combine(baseDir, "start-postgres.bat"),
                "@echo off\r\n\"" + pgCtl + "\" -D \"" + pgData + "\" -l \"" + pgLog + "\" -o \"-p 5432\" start\r\n");
            File.WriteAllText(Path.Combine(baseDir, "stop-postgres.bat"),
                "@echo off\r\n\"" + pgCtl + "\" -D \"" + pgData + "\" stop\r\n");
            File.WriteAllText(Path.Combine(baseDir, "start-all.bat"),
                "@echo off\r\ncall \"" + Path.Combine(baseDir, "start-postgres.bat") + "\"\r\n" +
                "start \"TTJobs AI Service (8000)\" cmd /k \"\"\"" + Path.Combine(baseDir, "start-ai.bat") + "\"\"\"\r\n" +
                "start \"TTJobs Backend (8080)\" cmd /k \"\"\"" + Path.Combine(baseDir, "start-backend.bat") + "\"\"\"\r\n" +
                "start \"TTJobs Frontend (5173)\" cmd /k \"\"\"" + Path.Combine(baseDir, "start-frontend.bat") + "\"\"\"\r\n");
        }

        private static void LaunchBatchWindow(string baseDir, string batName, string title, string content)
        {
            string batPath = Path.Combine(baseDir, batName);
            File.WriteAllText(batPath, content, new UTF8Encoding(false));
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/c start \"" + title + "\" cmd /k \"\"" + batPath + "\"\"",
                WorkingDirectory = baseDir,
                UseShellExecute = true
            });
        }

        private static string FindDockerExe()
        {
            return FindExecutable("docker.exe", new[] { @"C:\Program Files\Docker\Docker\resources\bin\docker.exe" });
        }

        private static string EnsureDockerRunning()
        {
            string dockerExe = FindDockerExe();
            if (dockerExe == null)
            {
                string winget = FindExecutable("winget.exe", new string[0]);
                if (winget == null)
                {
                    Console.WriteLine("[LOI] Chua cai Docker Desktop va khong co winget.");
                    return null;
                }
                Console.WriteLine("  -> Dang cai Docker Desktop qua winget...");
                RunProcess(winget, "install --id Docker.DockerDesktop -e --accept-source-agreements --accept-package-agreements", Environment.CurrentDirectory, true);
                RefreshPath();
                dockerExe = FindDockerExe();
                if (dockerExe == null)
                {
                    Console.WriteLine("[THONG BAO] Neu can bat Virtual Machine Platform, hay chay Admin PowerShell: wsl --install, restart may roi chon [1], hoac chon ngay [2] Portable khong can Docker.");
                    return null;
                }
            }
            if (RunProcess(dockerExe, "info", Environment.CurrentDirectory, false) == 0) return dockerExe;
            string desktop = @"C:\Program Files\Docker\Docker\Docker Desktop.exe";
            if (File.Exists(desktop))
            {
                Console.WriteLine("  -> Dang bat Docker Desktop...");
                try { Process.Start(new ProcessStartInfo(desktop) { UseShellExecute = true }); } catch { }
                for (int i = 0; i < 45; i++)
                {
                    Thread.Sleep(2000);
                    if (RunProcess(dockerExe, "info", Environment.CurrentDirectory, false) == 0) return dockerExe;
                }
            }
            return null;
        }

        private static int RunComposeCommand(string repoDir, string subArgs)
        {
            if (!File.Exists(Path.Combine(repoDir, ComposeFile))) { Console.WriteLine("Chua thay repo tai: " + repoDir); return 1; }
            string d = FindDockerExe();
            if (d == null) { Console.WriteLine("Khong tim thay docker.exe."); return 1; }
            return RunProcess(d, "compose -f " + ComposeFile + " " + subArgs, repoDir, true);
        }

        private static void DownloadFile(string url, string dest)
        {
            using (var wc = new WebClient())
            {
                wc.Headers.Add("User-Agent", "TTJobsSetup/1.0");
                wc.DownloadFile(url, dest);
            }
        }

        private static bool IsPortListening(int port)
        {
            try
            {
                using (var tcp = new TcpClient())
                {
                    var ar = tcp.BeginConnect("127.0.0.1", port, null, null);
                    bool ok = ar.AsyncWaitHandle.WaitOne(350);
                    if (ok) tcp.EndConnect(ar);
                    return ok && tcp.Connected;
                }
            }
            catch { return false; }
        }

        private static bool WaitForPort(int port, int timeoutSec)
        {
            DateTime end = DateTime.UtcNow.AddSeconds(timeoutSec);
            while (DateTime.UtcNow < end)
            {
                if (IsPortListening(port)) return true;
                Thread.Sleep(2000);
            }
            return false;
        }

        private static bool WaitForHttp(string url, int timeoutSec)
        {
            DateTime end = DateTime.UtcNow.AddSeconds(timeoutSec);
            while (DateTime.UtcNow < end)
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(url);
                    req.Timeout = 3000;
                    using (var r = (HttpWebResponse)req.GetResponse())
                    {
                        if ((int)r.StatusCode >= 200 && (int)r.StatusCode < 400) return true;
                    }
                }
                catch { }
                Thread.Sleep(2500);
            }
            return false;
        }

        private static void OpenBrowser(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }

        private static string FindExecutable(string fileName, string[] extraPaths)
        {
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string dir in pathEnv.Split(';'))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                try { string p = Path.Combine(dir.Trim(), fileName); if (File.Exists(p)) return p; } catch { }
            }
            foreach (string p in extraPaths) { if (File.Exists(p)) return p; }
            return null;
        }

        private static void RefreshPath()
        {
            string m = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine) ?? "";
            string u = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? "";
            Environment.SetEnvironmentVariable("PATH", m + ";" + u);
        }

        private static int RunCmd(string cmd, string workingDir, bool streamOutput)
        {
            return RunProcess("cmd.exe", "/c " + cmd, workingDir, streamOutput);
        }

        private static int RunProcess(string fileName, string args, string workingDir, bool streamOutput)
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                WorkingDirectory = Directory.Exists(workingDir) ? workingDir : Environment.CurrentDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = !streamOutput,
                RedirectStandardError = !streamOutput,
                CreateNoWindow = !streamOutput
            };
            using (var p = Process.Start(psi))
            {
                if (!streamOutput) { p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd(); }
                p.WaitForExit();
                return p.ExitCode;
            }
        }

        private static string GenerateSecret(int length)
        {
            const string chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
            var bytes = new byte[length];
            using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(bytes);
            var sb = new StringBuilder(length);
            foreach (byte b in bytes) sb.Append(chars[b % chars.Length]);
            return sb.ToString();
        }

        private static void Pause()
        {
            Console.WriteLine("\nNhan Enter de quay lai menu...");
            Console.ReadLine();
        }
    }
}
