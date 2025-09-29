
using System.IO.Compression;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.FileProviders;
// Alias CLI Program to avoid name clash
using Migrator = ASP_dotnet_MigrationTool.Program;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllersWithViews();

var app = builder.Build();

// Static download folder
var downloadsPath = Path.Combine(app.Environment.ContentRootPath, "wwwroot", "downloads");
Directory.CreateDirectory(downloadsPath);
app.UseStaticFiles(new StaticFileOptions {
    FileProvider = new PhysicalFileProvider(downloadsPath),
    RequestPath = "/files"
});

app.UseStaticFiles();
app.MapControllerRoute(name: "default", pattern: "{controller=Upload}/{action=Index}/{id?}");
app.MapGet("/", () => Results.Redirect("/Upload"));

app.Run();

public class UploadController : Controller
{
    [HttpGet("/Upload")]
    public IActionResult Index() => View();

    [HttpGet("/Done")]
    public IActionResult Done(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return Redirect("/Upload");
        ViewBag.Url = Url.Content($"/files/{id}.zip");
        return View();
    }

    [HttpPost("/Upload")]
    [RequestSizeLimit(long.MaxValue)]
    public async Task<IActionResult> DoUpload(IFormFile legacyZip, string @namespace)
    {
        if (legacyZip is null || legacyZip.Length == 0)
            return BadRequest("Please upload a legacy .zip");

        if (string.IsNullOrWhiteSpace(@namespace))
            @namespace = "SampleApp.ViewModels";

        var tempRoot = Path.Combine(Path.GetTempPath(), "wf2dotvvm_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        var zipPath = Path.Combine(tempRoot, "legacy.zip");
        using (var fs = System.IO.File.Create(zipPath))
            await legacyZip.CopyToAsync(fs);

        var legacyRoot = Path.Combine(tempRoot, "legacy");
        Directory.CreateDirectory(legacyRoot);
        ZipFile.ExtractToDirectory(zipPath, legacyRoot, overwriteFiles: true);

        var outDir = Path.Combine(tempRoot, "out");
        Migrator.MigrateFolder(legacyRoot, outDir, @namespace);

        var id = Guid.NewGuid().ToString("N");
        var outZip = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "downloads", id + ".zip");
        if (System.IO.File.Exists(outZip)) System.IO.File.Delete(outZip);
        ZipFile.CreateFromDirectory(outDir, outZip);

        return Redirect($"/Done?id={id}");
    }
}
