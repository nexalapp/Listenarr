/*
 * Listenarr - Audiobook Management System
 * Copyright (C) 2024-2026 Listenarr Contributors
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU Affero General Public License as published
 * by the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
 * GNU Affero General Public License for more details.
 *
 * You should have received a copy of the GNU Affero General Public License
 * along with this program. If not, see <https://www.gnu.org/licenses/>.
 */

using Serilog;

namespace Listenarr.Api.Startup;

public static class ListenarrStaticAssetsStartup
{
    public static WebApplication MapListenarrStaticAssets(this WebApplication app)
    {
        var fileSystem = app.Services.GetRequiredService<IFileSystem>();
        var frontendPlaceholderPath = Path.Join(app.Environment.ContentRootPath, "..", "fe", "public", "placeholder.svg");
        app.MapGet("/placeholder.svg", async context =>
        {
            try
            {
                if (fileSystem.FileExists(frontendPlaceholderPath))
                {
                    context.Response.ContentType = "image/svg+xml";
                    context.Response.Headers.CacheControl = "public, max-age=300";
                    await context.Response.SendFileAsync(frontendPlaceholderPath);
                    return;
                }

                var fallback = Path.Join(app.Environment.ContentRootPath, "wwwroot", "placeholder.svg");
                if (fileSystem.FileExists(fallback))
                {
                    context.Response.ContentType = "image/svg+xml";
                    context.Response.Headers.CacheControl = "public, max-age=300";
                    await context.Response.SendFileAsync(fallback);
                    return;
                }

                context.Response.StatusCode = StatusCodes.Status404NotFound;
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException && ex is not StackOverflowException)
            {
                Log.Logger.Debug(ex, "Failed to serve fallback placeholder image");
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            }
        });

        app.UseDefaultFiles();

        // Who may keep what, and for how long.
        //
        // Nothing said, so browsers guessed - and the guess for a file with no
        // Cache-Control is a tenth of its age, which for an index.html written an hour
        // ago is six minutes of not asking. index.html is the only file that names the
        // hashed bundles, so a stale copy of it pins a browser to the old application
        // entirely: after a deploy the page kept rendering the previous version's text
        // with the new server answering behind it, and only a hard reload fixed it.
        //
        // The hashed files are the opposite case. Their names change whenever their
        // contents do, so they can be kept for a year and never revalidated.
        app.UseStaticFiles(CachePolicy());

        var cacheImagesPath = Path.Join(app.Environment.ContentRootPath, "config", "cache", "images");
        if (fileSystem.DirectoryExists(cacheImagesPath))
        {
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(cacheImagesPath),
                RequestPath = "/config/cache/images"
            });
        }

        return app;
    }

    /// <summary>
    /// Who may keep what, and for how long.
    ///
    /// <para>
    /// Nothing said it, so browsers guessed - and the guess for a file with no
    /// Cache-Control is a tenth of its age, which for an index.html written an hour ago
    /// is six minutes of not asking. index.html is the only file that names the hashed
    /// bundles, so a stale copy of it pins a browser to the whole of the previous
    /// application: after a deploy the page went on rendering the old version's text
    /// with the new server answering behind it, and only a hard reload cleared it.
    /// </para>
    ///
    /// <para>
    /// The hashed files are the opposite case. Their names change whenever their
    /// contents do, so they can be kept for a year and never asked about again.
    /// </para>
    ///
    /// <para>
    /// Shared with the SPA fallback, which serves index.html for every client route and
    /// has static-file options of its own - headers set only here would miss every deep
    /// link, which is most of how the app is opened.
    /// </para>
    /// </summary>
    public static StaticFileOptions CachePolicy() => new()
    {
        OnPrepareResponse = context =>
        {
            var path = context.Context.Request.Path.Value ?? string.Empty;
            context.Context.Response.Headers.CacheControl =
                path.StartsWith("/assets/", StringComparison.OrdinalIgnoreCase)
                    ? "public, max-age=31536000, immutable"
                    : "no-cache";
        }
    };
}
