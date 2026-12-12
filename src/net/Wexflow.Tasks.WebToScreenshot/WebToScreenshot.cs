using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using Wexflow.Core;

namespace Wexflow.Tasks.WebToScreenshot
{
    public class WebToScreenshot : Task
    {
        public string[] Urls { get; }

        public WebToScreenshot(XElement xe, Workflow wf) : base(xe, wf)
        {
            Urls = GetSettings("url");
        }

        public override TaskStatus Run()
        {
            Info("Taking screenshots...");
            var status = Status.Success;

            if (Urls != null && Urls.Length > 0)
            {
                var success = true;
                var atLeastOneSuccess = false;

                var options = new ChromeOptions();
                options.AddArgument("--headless=new");
                options.AddArgument("--no-sandbox");
                options.AddArgument("--disable-dev-shm-usage");
                options.AddArgument("--disable-gpu");
                options.AddArgument("--window-size=1920,1080");

                try
                {
                    using (var driver = CreateChromeDriver(options))
                    {
                        foreach (var url in Urls)
                        {
                            try
                            {
                                driver.Navigate().GoToUrl(url);
                                var ss = ((ITakesScreenshot)driver).GetScreenshot();

                                var destFile = Path.Combine(Workflow.WorkflowTempFolder,
                                    $"WebToScreenshot_{DateTime.Now:yyyy-MM-dd-HH-mm-ss-fff}.png");

                                ss.SaveAsFile(destFile);

                                if (!atLeastOneSuccess)
                                {
                                    atLeastOneSuccess = true;
                                }

                                InfoFormat("Screenshot of {0} taken with success -> {1}", url, destFile);
                                Files.Add(new FileInf(destFile, Id));
                            }
                            catch (ThreadAbortException)
                            {
                                throw;
                            }
                            catch (Exception e)
                            {
                                ErrorFormat("An error occured while taking the screenshot of {0}: {1}", url, e.Message);
                                success = false;
                            }
                        }
                    }
                }
                catch (ThreadAbortException)
                {
                    throw;
                }
                catch (Exception e)
                {
                    ErrorFormat("An error occured while initializing ChromeDriver: {0}", e.Message);
                    success = false;
                }

                if (!success && atLeastOneSuccess)
                {
                    status = Status.Warning;
                }
                else if (!success)
                {
                    status = Status.Error;
                }
            }

            Info("Task finished.");
            return new TaskStatus(status);
        }

        private static ChromeDriver CreateChromeDriver(ChromeOptions options)
        {
            var timeout = TimeSpan.FromSeconds(60);
            var envDir = Environment.GetEnvironmentVariable("CHROMEWEBDRIVER");
            var driverExe = Environment.OSVersion.Platform == PlatformID.Win32NT ? "chromedriver.exe" : "chromedriver";

            var service = !string.IsNullOrEmpty(envDir) && File.Exists(Path.Combine(envDir, driverExe))
                ? ChromeDriverService.CreateDefaultService(envDir)
                : ChromeDriverService.CreateDefaultService();

            service.HideCommandPromptWindow = true;
            service.InitializationTimeout = timeout;

            return new ChromeDriver(service, options, timeout);
        }

        private static string FindChromeDriverDirectory()
        {
            var driverExe = Environment.OSVersion.Platform == PlatformID.Win32NT ? "chromedriver.exe" : "chromedriver";

            var envDir = Environment.GetEnvironmentVariable("CHROMEWEBDRIVER");
            if (!string.IsNullOrEmpty(envDir) && File.Exists(Path.Combine(envDir, driverExe)))
            {
                return envDir;
            }

            var assemblyDir = Path.GetDirectoryName(typeof(WebToScreenshot).Assembly.Location);
            if (!string.IsNullOrEmpty(assemblyDir) && File.Exists(Path.Combine(assemblyDir, driverExe)))
            {
                return assemblyDir;
            }

            if (File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, driverExe)))
            {
                return AppDomain.CurrentDomain.BaseDirectory;
            }

            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var cacheRoot = Path.Combine(userProfile, ".cache", "selenium", "chromedriver");
            if (Directory.Exists(cacheRoot))
            {
                var cachedDriver = Directory.GetFiles(cacheRoot, driverExe, SearchOption.AllDirectories)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();

                if (!string.IsNullOrEmpty(cachedDriver))
                {
                    return Path.GetDirectoryName(cachedDriver);
                }
            }

            return null;
        }
    }
}
