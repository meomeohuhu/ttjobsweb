using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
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

        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.InputEncoding = Encoding.UTF8;
            Console.Title = "TTJobs One-Click Docker Launcher";

            string baseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            string repoDir = ResolveRepoDir(baseDir);

            if (args.Length > 0)
            {
                string cmd = args[0].Trim().ToLowerInvariant();
                if (cmd == "--check")
                {
                    return RunSelfCheck(repoDir);
                }
                if (cmd == "--auto" || cmd == "start")
                {
                    return DeployAndStart(repoDir, interactive: false);
                }
                if (cmd == "stop" || cmd == "down")
                {
                    return RunComposeCommand(repoDir, "down");
                }
                if (cmd == "status" || cmd == "ps")
                {
                    return RunComposeCommand(repoDir, "ps");
                }
                if (cmd == "logs")
                {
                    return RunComposeCommand(repoDir, "logs -n 80");
                }
            }

            return RunMenu(repoDir);
        }

        private static int RunMenu(string repoDir)
        {
            while (true)
            {
                Console.WriteLine();
                Console.WriteLine("============================================================");
                Console.WriteLine("  TTJOBS - CAI DAT & CHAY TOAN BO HE THONG (ALL-IN-ONE)");
                Console.WriteLine("============================================================");
                Console.WriteLine("  Thu muc du an : " + repoDir);
                Console.WriteLine("  Images Docker : " + DockerUser + "/ttjobs-{backend,frontend,ai}:" + ImageTag);
                Console.WriteLine("------------------------------------------------------------");
                Console.WriteLine("  [1] Cai dat / Cap nhat & Khoi chay TTJobs (Tu dong het)");
                Console.WriteLine("  [2] Kiem tra trang thai container (docker compose ps)");
                Console.WriteLine("  [3] Xem 80 dong log gan nhat");
                Console.WriteLine("  [4] Dung he thong (docker compose down)");
                Console.WriteLine("  [0] Thoat");
                Console.Write("Chon muc [1]: ");

                string choice = (Console.ReadLine() ?? "").Trim();
                if (string.IsNullOrEmpty(choice)) choice = "1";

                if (choice == "0") return 0;
                if (choice == "1")
                {
                    DeployAndStart(repoDir, interactive: true);
                    Pause();
                }
                else if (choice == "2")
                {
                    RunComposeCommand(repoDir, "ps");
                    Pause();
                }
                else if (choice == "3")
                {
                    RunComposeCommand(repoDir, "logs -n 80");
                    Pause();
                }
                else if (choice == "4")
                {
                    RunComposeCommand(repoDir, "down");
                    Pause();
                }
                else
                {
                    Console.WriteLine("Lua chon khong hop le.");
                }
            }
        }

        private static string ResolveRepoDir(string baseDir)
        {
            if (File.Exists(Path.Combine(baseDir, ComposeFile)))
            {
                return baseDir;
            }
            string sub = Path.Combine(baseDir, "ttjobsweb");
            return sub;
        }

        private static int RunSelfCheck(string repoDir)
        {
            string gitExe = FindExecutable("git.exe", new[] {
                @"C:\Program Files\Git\cmd\git.exe",
                @"C:\Program Files (x86)\Git\cmd\git.exe",
                @"E:\ttjobs-dev\tools\git\cmd\git.exe"
            });
            string dockerExe = FindExecutable("docker.exe", new[] {
                @"C:\Program Files\Docker\Docker\resources\bin\docker.exe"
            });
            Console.WriteLine("SELF_CHECK_OK");
            Console.WriteLine("RepoDir: " + repoDir);
            Console.WriteLine("Git: " + (gitExe ?? "NOT_FOUND"));
            Console.WriteLine("Docker: " + (dockerExe ?? "NOT_FOUND"));
            Console.WriteLine("SecretSampleLen: " + GenerateSecret(64).Length);
            return 0;
        }

        private static int DeployAndStart(string repoDir, bool interactive)
        {
            Console.WriteLine("\n[1/6] Kiem tra Git...");
            string gitExe = EnsureGit();
            if (gitExe == null)
            {
                Console.WriteLine("[LOI] Khong tim thay Git va khong the tu cai qua winget.");
                Console.WriteLine("Vui long cai Git tai: https://git-scm.com/download/win");
                return 1;
            }
            Console.WriteLine("  -> Git OK: " + gitExe);

            Console.WriteLine("\n[2/6] Kiem tra Docker Desktop...");
            string dockerExe = EnsureDockerRunning();
            if (dockerExe == null)
            {
                return 1;
            }
            Console.WriteLine("  -> Docker san sang: " + dockerExe);

            Console.WriteLine("\n[3/6] Dong bo ma nguon ttjobsweb...");
            if (!Directory.Exists(repoDir) || !File.Exists(Path.Combine(repoDir, ComposeFile)))
            {
                string parent = Path.GetDirectoryName(repoDir);
                if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
                int code = RunProcess(gitExe, "clone \"" + RepoUrl + "\" \"" + repoDir + "\"", parent, streamOutput: true);
                if (code != 0)
                {
                    Console.WriteLine("[LOI] git clone that bai (ma loi " + code + ").");
                    return code;
                }
            }
            else
            {
                int code = RunProcess(gitExe, "-C \"" + repoDir + "\" pull --ff-only origin main", repoDir, streamOutput: true);
                if (code != 0)
                {
                    Console.WriteLine("[CANH BAO] git pull khong thanh cong, tiep tuc dung ban hien tai.");
                }
            }

            Console.WriteLine("\n[4/6] Cau hinh file .env...");
            EnsureEnvFile(repoDir);

            Console.WriteLine("\n[5/6] Keo image moi nhat tu Docker Hub (pull)...");
            int pullCode = RunProcess(dockerExe, "compose -f " + ComposeFile + " pull", repoDir, streamOutput: true);
            if (pullCode != 0)
            {
                Console.WriteLine("[LOI] docker compose pull that bai (ma loi " + pullCode + ").");
                return pullCode;
            }

            Console.WriteLine("\n[6/6] Khoi chay toan bo service (up -d)...");
            int upCode = RunProcess(dockerExe, "compose -f " + ComposeFile + " up -d", repoDir, streamOutput: true);
            if (upCode != 0)
            {
                Console.WriteLine("[LOI] docker compose up -d that bai (ma loi " + upCode + ").");
                return upCode;
            }

            Console.WriteLine("\nDang cho Web (http://localhost:8081) va Backend/AI khoi dong (toi da 120s)...");
            bool ready = WaitForHttp("http://localhost:8081", 120);
            RunProcess(dockerExe, "compose -f " + ComposeFile + " ps", repoDir, streamOutput: true);

            Console.WriteLine();
            Console.WriteLine("============================================================");
            Console.WriteLine(ready ? "  HOAN TAT! TTJOBS DA SAN SANG!" : "  DA KHOI CHAY CONTAINER (vui long doi them vai giay)");
            Console.WriteLine("  Web App : http://localhost:8081");
            Console.WriteLine("  pgAdmin : http://localhost:5051");
            Console.WriteLine("  File .env: " + Path.Combine(repoDir, ".env"));
            Console.WriteLine("============================================================");

            if (ready || interactive)
            {
                try { Process.Start(new ProcessStartInfo("http://localhost:8081") { UseShellExecute = true }); }
                catch { }
            }
            return 0;
        }

        private static string EnsureGit()
        {
            string[] candidates = {
                @"C:\Program Files\Git\cmd\git.exe",
                @"C:\Program Files (x86)\Git\cmd\git.exe",
                @"E:\ttjobs-dev\tools\git\cmd\git.exe"
            };
            string found = FindExecutable("git.exe", candidates);
            if (found != null) return found;

            string winget = FindExecutable("winget.exe", new string[0]);
            if (winget == null) return null;

            Console.WriteLine("  -> Chua co Git, dang tu cai qua winget...");
            RunProcess(winget, "install --id Git.Git -e --accept-source-agreements --accept-package-agreements", Environment.CurrentDirectory, true);
            RefreshPath();
            return FindExecutable("git.exe", candidates);
        }

        private static string EnsureDockerRunning()
        {
            string[] candidates = {
                @"C:\Program Files\Docker\Docker\resources\bin\docker.exe"
            };
            string dockerExe = FindExecutable("docker.exe", candidates);

            if (dockerExe == null)
            {
                string winget = FindExecutable("winget.exe", new string[0]);
                if (winget == null)
                {
                    Console.WriteLine("[LOI] Chua cai Docker Desktop va may khong co winget.");
                    Console.WriteLine("Tai Docker Desktop tai: https://www.docker.com/products/docker-desktop/");
                    return null;
                }
                Console.WriteLine("  -> Chua co Docker Desktop, dang cai qua winget (co the hoi quyen Admin)...");
                int wCode = RunProcess(winget, "install --id Docker.DockerDesktop -e --accept-source-agreements --accept-package-agreements", Environment.CurrentDirectory, true);
                RefreshPath();
                dockerExe = FindExecutable("docker.exe", candidates);
                if (wCode != 0 || dockerExe == null)
                {
                    Console.WriteLine("[THONG BAO] Neu may vua cai Docker Desktop lan dau hoac can bat Virtual Machine Platform,");
                    Console.WriteLine("hay mo PowerShell (Run as Administrator) chay: wsl --install , khoi dong lai may roi chay lai file .exe nay.");
                    return null;
                }
            }

            if (CheckDockerDaemon(dockerExe))
            {
                return dockerExe;
            }

            string desktopExe = @"C:\Program Files\Docker\Docker\Docker Desktop.exe";
            if (File.Exists(desktopExe))
            {
                Console.WriteLine("  -> Docker Desktop chua bat, dang khoi dong Docker Desktop...");
                try { Process.Start(new ProcessStartInfo(desktopExe) { UseShellExecute = true }); } catch { }
                for (int i = 0; i < 45; i++)
                {
                    Thread.Sleep(2000);
                    if (CheckDockerDaemon(dockerExe)) return dockerExe;
                    if (i % 5 == 4) Console.WriteLine("  -> Van dang cho Docker Engine san sang...");
                }
            }

            Console.WriteLine("[LOI] Docker Engine chua phan hoi. Hay mo Docker Desktop va kiem tra WSL2/Virtual Machine Platform roi thu lai.");
            return null;
        }

        private static bool CheckDockerDaemon(string dockerExe)
        {
            return RunProcess(dockerExe, "info", Environment.CurrentDirectory, streamOutput: false) == 0;
        }

        private static void EnsureEnvFile(string repoDir)
        {
            string envPath = Path.Combine(repoDir, ".env");
            if (File.Exists(envPath))
            {
                string existing = File.ReadAllText(envPath, Encoding.UTF8);
                bool changed = false;
                if (existing.Contains("CHANGE_ME_DOCKERHUB_USER")) { existing = existing.Replace("CHANGE_ME_DOCKERHUB_USER", DockerUser); changed = true; }
                if (existing.Contains("CHANGE_ME_STRONG_POSTGRES_PASSWORD")) { existing = existing.Replace("CHANGE_ME_STRONG_POSTGRES_PASSWORD", GenerateSecret(24)); changed = true; }
                if (existing.Contains("CHANGE_ME_USE_A_RANDOM_SECRET_AT_LEAST_64_ASCII_CHARACTERS_LONG")) { existing = existing.Replace("CHANGE_ME_USE_A_RANDOM_SECRET_AT_LEAST_64_ASCII_CHARACTERS_LONG", GenerateSecret(64)); changed = true; }
                if (existing.Contains("CHANGE_ME_STRONG_PGADMIN_PASSWORD")) { existing = existing.Replace("CHANGE_ME_STRONG_PGADMIN_PASSWORD", GenerateSecret(20)); changed = true; }
                if (existing.Contains("https://CHANGE_ME_DOMAIN")) { existing = existing.Replace("https://CHANGE_ME_DOMAIN", "http://localhost:8081"); changed = true; }
                if (existing.Contains("CHANGE_ME_DOMAIN")) { existing = existing.Replace("CHANGE_ME_DOMAIN", "ttjobs.local"); changed = true; }
                if (changed)
                {
                    File.WriteAllText(envPath, existing, new UTF8Encoding(false));
                    Console.WriteLine("  -> Da cap nhat gia tri mac dinh an toan cho .env.");
                }
                else
                {
                    Console.WriteLine("  -> Giu nguyen .env hien co.");
                }
                return;
            }

            string pgPass = GenerateSecret(24);
            string jwtSecret = GenerateSecret(64);
            string pgAdminPass = GenerateSecret(20);

            var sb = new StringBuilder();
            sb.AppendLine("DOCKER_USER=" + DockerUser);
            sb.AppendLine("IMAGE_TAG=" + ImageTag);
            sb.AppendLine("TTJOBS_PUBLIC_URL=http://localhost:8081");
            sb.AppendLine("TTJOBS_APP_BASE_URL=http://localhost:8081");
            sb.AppendLine("TTJOBS_CORS_ALLOWED_ORIGINS=http://localhost:8081,http://127.0.0.1:8081");
            sb.AppendLine("VITE_ENABLE_DEMO_FALLBACK=false");
            sb.AppendLine("POSTGRES_DB=ttjobs");
            sb.AppendLine("POSTGRES_USER=ttjobs");
            sb.AppendLine("POSTGRES_PASSWORD=" + pgPass);
            sb.AppendLine("JWT_SECRET=" + jwtSecret);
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
            sb.AppendLine("TTJOBS_EMAIL_ENABLED=false");
            sb.AppendLine("TTJOBS_EMAIL_FROM=no-reply@ttjobs.local");
            sb.AppendLine("SPRING_MAIL_HOST=smtp.gmail.com");
            sb.AppendLine("SPRING_MAIL_PORT=587");
            sb.AppendLine("SPRING_MAIL_USERNAME=");
            sb.AppendLine("SPRING_MAIL_PASSWORD=");
            sb.AppendLine("SPRING_MAIL_SMTP_AUTH=true");
            sb.AppendLine("SPRING_MAIL_STARTTLS_ENABLE=true");
            sb.AppendLine("CLOUDINARY_CLOUD_NAME=");
            sb.AppendLine("CLOUDINARY_API_KEY=");
            sb.AppendLine("CLOUDINARY_API_SECRET=");
            sb.AppendLine("PGADMIN_DEFAULT_EMAIL=admin@ttjobs.local");
            sb.AppendLine("PGADMIN_DEFAULT_PASSWORD=" + pgAdminPass);

            File.WriteAllText(envPath, sb.ToString(), new UTF8Encoding(false));
            Console.WriteLine("  -> Da tao file .env moi voi mat khau & JWT secret ngau nhien.");
        }

        private static int RunComposeCommand(string repoDir, string subArgs)
        {
            if (!File.Exists(Path.Combine(repoDir, ComposeFile)))
            {
                Console.WriteLine("[LOI] Chua thay thu muc du an tai: " + repoDir);
                return 1;
            }
            string dockerExe = FindExecutable("docker.exe", new[] { @"C:\Program Files\Docker\Docker\resources\bin\docker.exe" });
            if (dockerExe == null)
            {
                Console.WriteLine("[LOI] Khong tim thay docker.exe.");
                return 1;
            }
            return RunProcess(dockerExe, "compose -f " + ComposeFile + " " + subArgs, repoDir, streamOutput: true);
        }

        private static bool WaitForHttp(string url, int timeoutSeconds)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(url);
                    req.Timeout = 3000;
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    {
                        if ((int)resp.StatusCode >= 200 && (int)resp.StatusCode < 400)
                        {
                            return true;
                        }
                    }
                }
                catch { }
                Thread.Sleep(2500);
            }
            return false;
        }

        private static string FindExecutable(string fileName, string[] extraPaths)
        {
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string dir in pathEnv.Split(';'))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                try
                {
                    string candidate = Path.Combine(dir.Trim(), fileName);
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
            foreach (string p in extraPaths)
            {
                if (File.Exists(p)) return p;
            }
            return null;
        }

        private static void RefreshPath()
        {
            string machine = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine) ?? "";
            string user = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? "";
            Environment.SetEnvironmentVariable("PATH", machine + ";" + user);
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
            using (var proc = Process.Start(psi))
            {
                if (!streamOutput)
                {
                    proc.StandardOutput.ReadToEnd();
                    proc.StandardError.ReadToEnd();
                }
                proc.WaitForExit();
                return proc.ExitCode;
            }
        }

        private static string GenerateSecret(int length)
        {
            const string chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
            var bytes = new byte[length];
            using (var rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(bytes);
            }
            var result = new StringBuilder(length);
            foreach (byte b in bytes)
            {
                result.Append(chars[b % chars.Length]);
            }
            return result.ToString();
        }

        private static void Pause()
        {
            Console.WriteLine("\nNhan Enter de tiep tuc...");
            Console.ReadLine();
        }
    }
}
