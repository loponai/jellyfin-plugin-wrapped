using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Mime;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.Wrapped.Stats;
using MediaBrowser.Controller;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Wrapped.Api;

/// <summary>
/// Wrapped API and web page. Everything is served by this server; the page makes no outside calls.
/// </summary>
[ApiController]
[Route("Wrapped")]
public class WrappedController : ControllerBase
{
    private const string ResourcePrefix = "Jellyfin.Plugin.Wrapped.Web.";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    private readonly WrappedStatsService _stats;
    private readonly IServerApplicationHost _host;

    /// <summary>Initializes a new instance of the <see cref="WrappedController"/> class.</summary>
    /// <param name="stats">Stats service.</param>
    /// <param name="host">Server host.</param>
    public WrappedController(WrappedStatsService stats, IServerApplicationHost host)
    {
        _stats = stats;
        _host = host;
    }

    private static Configuration.PluginConfiguration Config => Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();

    /// <summary>The Wrapped page and its files. The page itself holds no data; it asks the API below with the viewer's own sign in.</summary>
    /// <param name="file">File name.</param>
    /// <returns>The file.</returns>
    [HttpGet("Web")]
    [HttpGet("Web/{*file}")]
    [AllowAnonymous]
    [ApiExplorerSettings(IgnoreApi = true)]
    public ActionResult GetWebFile([FromRoute] string? file)
    {
        if (string.IsNullOrEmpty(file))
        {
            var path = Request.Path.Value ?? string.Empty;
            if (!path.EndsWith('/'))
            {
                return Redirect(Request.PathBase + path + "/");
            }

            file = "index.html";
        }

        if (file.Contains("..", StringComparison.Ordinal) || file.Contains('\\', StringComparison.Ordinal))
        {
            return NotFound();
        }

        var name = ResourcePrefix + file.Replace('/', '.');
        var asm = Assembly.GetExecutingAssembly();
        if (!asm.GetManifestResourceNames().Contains(name, StringComparer.Ordinal))
        {
            return NotFound();
        }

        var stream = asm.GetManifestResourceStream(name)!;
        Response.Headers["Cache-Control"] = file.EndsWith(".woff2", StringComparison.Ordinal) ? "public, max-age=604800" : "no-cache";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(stream, ContentType(file));
    }

    /// <summary>Who is looking, and which years have history.</summary>
    /// <returns>Viewer info.</returns>
    [HttpGet("Me")]
    [Authorize]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult GetMe()
    {
        var userId = CurrentUserId();
        if (userId is null)
        {
            return Unauthorized();
        }

        var user = _stats.GetUser(userId.Value);
        var isAdmin = IsAdmin();
        var info = new MeInfo
        {
            UserId = userId.Value.ToString("N"),
            UserName = user?.Username ?? string.Empty,
            IsAdmin = isAdmin,
            CanSeeServer = isAdmin || Config.AllowUsersToSeeServerTotals,
            ShowCardFooter = Config.ShowCardFooter,
            ServerName = _host.FriendlyName ?? "Jellyfin",
            CurrentYear = DateTime.Now.Year,
            Years = _stats.GetYears(isAdmin ? null : userId)
        };

        if (isAdmin)
        {
            info.Users = _stats.GetCountedUsers()
                .Select(u => new UserTotal { Id = u.Id.ToString("N"), Name = u.Username, HasImage = u.ProfileImage is not null })
                .OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        return Json(info);
    }

    /// <summary>The year in review.</summary>
    /// <param name="year">Year. Defaults to the current year.</param>
    /// <param name="userId">A user id, "me" (default) or "server". Other users and per user totals need an administrator.</param>
    /// <returns>Stats.</returns>
    [HttpGet("Stats")]
    [Authorize]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult GetStats([FromQuery] int? year, [FromQuery] string? userId)
    {
        var me = CurrentUserId();
        if (me is null)
        {
            return Unauthorized();
        }

        var y = year ?? DateTime.Now.Year;
        if (y < 1990 || y > DateTime.Now.Year + 1)
        {
            return BadRequest("year is out of range");
        }

        var isAdmin = IsAdmin();
        WrappedStats result;
        if (string.Equals(userId, "server", StringComparison.OrdinalIgnoreCase))
        {
            if (!isAdmin && !Config.AllowUsersToSeeServerTotals)
            {
                return Forbid();
            }

            result = _stats.GetStats(y, null, isAdmin);
        }
        else
        {
            var target = me.Value;
            if (!string.IsNullOrEmpty(userId) && !string.Equals(userId, "me", StringComparison.OrdinalIgnoreCase))
            {
                if (!Guid.TryParse(userId, out target))
                {
                    return BadRequest("userId must be a user id, me or server");
                }

                if (target != me.Value && !isAdmin)
                {
                    return Forbid();
                }

                if (_stats.GetUser(target) is null)
                {
                    return NotFound();
                }
            }

            result = _stats.GetStats(y, target, false);
        }

        result.ServerName = _host.FriendlyName ?? "Jellyfin";
        return Json(result);
    }

    // Jellyfin answers in PascalCase; Wrapped keeps its own small API in camelCase for the page.
    private static JsonResult Json(object value) => new(value, JsonOptions);

    private static string ContentType(string file)
    {
        var ext = Path.GetExtension(file).ToLowerInvariant();
        return ext switch
        {
            ".html" => "text/html; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".woff2" => "font/woff2",
            ".svg" => "image/svg+xml",
            ".png" => "image/png",
            ".txt" => "text/plain; charset=utf-8",
            _ => "application/octet-stream"
        };
    }

    private Guid? CurrentUserId()
    {
        var value = User.Claims.FirstOrDefault(c => string.Equals(c.Type, "Jellyfin-UserId", StringComparison.OrdinalIgnoreCase))?.Value;
        return Guid.TryParse(value, out var id) && id != Guid.Empty ? id : null;
    }

    private bool IsAdmin() => User.IsInRole("Administrator");
}
