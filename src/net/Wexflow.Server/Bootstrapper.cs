using Nancy;
using Nancy.Bootstrapper;
using Nancy.Conventions;
using Nancy.TinyIoc;
using System;
using System.Collections.Specialized;
using System.Configuration;
using System.IO;

namespace Wexflow.Server
{
    public class Bootstrapper : DefaultNancyBootstrapper
    {
        public static NameValueCollection Config = ConfigurationManager.AppSettings;

        private readonly IAppConfiguration _appConfig;

        public Bootstrapper()
        {
        }

        public Bootstrapper(IAppConfiguration appConfig)
        {
            _appConfig = appConfig;
        }

        protected override void ConfigureApplicationContainer(TinyIoCContainer container)
        {
            base.ConfigureApplicationContainer(container);

            _ = container.Register(_appConfig);
        }

        protected override void ApplicationStartup(TinyIoCContainer container, IPipelines pipelines)
        {
            base.ApplicationStartup(container, pipelines);

            // disable HTTP TRACE method to prevent Cross-Site Tracing (XST) attacks
            pipelines.BeforeRequest += ctx =>
            {
                if (ctx.Request.Method.Equals("TRACE", StringComparison.OrdinalIgnoreCase))
                {
                    return new Response
                    {
                        StatusCode = HttpStatusCode.MethodNotAllowed,
                        ContentType = "text/plain",
                        Contents = stream =>
                        {
                            using (var writer = new StreamWriter(stream))
                            {
                                writer.Write("HTTP TRACE method is not allowed.");
                            }
                        }
                    };
                }

                return null; // Continue as normal
            };

            // register the global JWT pipeline
            pipelines.BeforeRequest += JwtPipeline.Before;
        }

        protected override void RequestStartup(TinyIoCContainer container, IPipelines pipelines, NancyContext context)
        {
            pipelines.AfterRequest += ctx =>
            {
                _ = ctx.Response.WithHeader("Access-Control-Allow-Origin", "*")
                    .WithHeader("Access-Control-Allow-Methods", "POST,GET,PUT,DELETE,OPTIONS,HEAD,PATCH")
                    .WithHeader("Access-Control-Allow-Headers", "Origin, X-Requested-With, Content-Type, Accept, Authorization");
            };
        }

        protected override void ConfigureConventions(NancyConventions conventions)
        {
            base.ConfigureConventions(conventions);

            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var configPath = Config["AdminFolder"]; // e.g., ".\\Admin" or "C:\\Some\\Folder"
            string adminFolder;

            if (Path.IsPathRooted(configPath))
            {
                adminFolder = configPath;
            }
            else
            {
                adminFolder = Path.Combine(baseDir, configPath);
            }

            if (!Directory.Exists(adminFolder))
            {
                throw new DirectoryNotFoundException($"Admin folder not found: {adminFolder}");
            }

            conventions.StaticContentsConventions.Clear();

            var swaggerConfigPath = Config["SwaggerFolder"];
            var swaggerFolder = !string.IsNullOrWhiteSpace(swaggerConfigPath)
                ? (Path.IsPathRooted(swaggerConfigPath) ? swaggerConfigPath : Path.Combine(baseDir, swaggerConfigPath))
                : Path.Combine(baseDir, "swagger-ui");

            if (Directory.Exists(swaggerFolder))
            {
                conventions.StaticContentsConventions.Add(CreateStaticFolderConvention("/swagger-ui", swaggerFolder, skipApiRoot: false));
            }

            conventions.StaticContentsConventions.Add(CreateStaticFolderConvention("/", adminFolder, skipApiRoot: true));
        }

        private static Func<NancyContext, string, Response> CreateStaticFolderConvention(string mountPath, string folderPath, bool skipApiRoot)
        {
            var normalizedMount = mountPath.TrimEnd('/');
            if (string.IsNullOrEmpty(normalizedMount))
            {
                normalizedMount = "/";
            }

            var normalizedFolder = Path
                .GetFullPath(folderPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

            return (ctx, rootPath) =>
            {
                var requestPath = ctx.Request.Path;

                if (normalizedMount == "/")
                {
                    if (!requestPath.StartsWith("/", StringComparison.OrdinalIgnoreCase))
                    {
                        return null;
                    }
                }
                else if (!string.Equals(requestPath, normalizedMount, StringComparison.OrdinalIgnoreCase) &&
                         !requestPath.StartsWith(normalizedMount + "/", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                // Skip API routes so parameters containing characters like ':' never hit the filesystem
                if (skipApiRoot)
                {
                    var root = $"/{WexflowService.ROOT.Trim('/')}";
                    if (root != "/" &&
                        (string.Equals(requestPath, root, StringComparison.OrdinalIgnoreCase) ||
                         requestPath.StartsWith($"{root}/", StringComparison.OrdinalIgnoreCase)))
                    {
                        return null;
                    }
                }

                var relativePath = normalizedMount == "/"
                    ? requestPath.Substring(1)
                    : requestPath.Substring(normalizedMount.Length).TrimStart('/');

                if (string.IsNullOrEmpty(relativePath))
                {
                    relativePath = "index.html";
                }

                string fullPath;
                try
                {
                    // Prevent directory traversal
                    fullPath = Path.GetFullPath(Path.Combine(folderPath, relativePath));
                }
                catch (ArgumentException)
                {
                    return null;
                }
                catch (NotSupportedException)
                {
                    return null;
                }

                if (!fullPath.StartsWith(normalizedFolder, StringComparison.OrdinalIgnoreCase))
                {
                    return HttpStatusCode.Forbidden;
                }

                if (!File.Exists(fullPath))
                {
                    return null;
                }

                var ext = Path.GetExtension(fullPath).ToLowerInvariant();
                var contentType = "application/octet-stream";

                switch (ext)
                {
                    case ".html": contentType = "text/html"; break;
                    case ".js": contentType = "application/javascript"; break;
                    case ".css": contentType = "text/css"; break;
                    case ".json": contentType = "application/json"; break;
                    case ".png": contentType = "image/png"; break;
                    case ".jpg":
                    case ".jpeg": contentType = "image/jpeg"; break;
                    case ".svg": contentType = "image/svg+xml"; break;
                }

                var bytes = File.ReadAllBytes(fullPath);

                return new Response
                {
                    StatusCode = HttpStatusCode.OK,
                    ContentType = contentType,
                    Contents = stream => stream.Write(bytes, 0, bytes.Length)
                };
            };
        }
    }
}
