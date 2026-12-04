using KeywordGraph.Api.Data;
using KeywordGraph.Api.Models;
using KeywordGraph.Api.Services;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;

// Єдина (інваріантна) культура: на україномовній Windows десятковий роздільник — кома, і "2.5" не розбирається
System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = System.Globalization.CultureInfo.InvariantCulture;
System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.Configure<AnalysisOptions>(builder.Configuration.GetSection("Analysis"));

// База даних (SQL Server). Рядок підключення — appsettings.json або змінна середовища ConnectionStrings__Default
builder.Services.AddDbContext<AppDb>(o =>
    o.UseSqlServer(builder.Configuration.GetConnectionString("Default"), sql => sql.EnableRetryOnFailure(5)));
builder.Services.AddScoped<AuthorService>();
builder.Services.AddScoped<ResultImporter>();
builder.Services.AddScoped<CorpusExporter>();
builder.Services.AddSingleton<AnalysisRunner>();
builder.Services.AddSingleton<CorpusStore>();

// CORS — щоб браузер міг завантажувати файли результатів напряму з API
var origins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? new[] { "http://localhost:5200" };
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(origins).AllowAnyMethod().AllowAnyHeader()));

const long maxBody = 524_288_000; // 500 МБ
builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = maxBody);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = maxBody);

var app = builder.Build();

// Створення схеми БД при старті (з повторними спробами — SQL Server може стартувати повільно)
if (builder.Configuration.GetValue("Analysis:UseDatabase", true))
{
    for (int attempt = 1; attempt <= 30; attempt++)
    {
        try
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDb>();
            db.Database.EnsureCreated();
            SchemaPatch.Apply(db);          // додає таблиці, які з'явилися пізніше, до вже існуючої бази
            app.Logger.LogInformation("БД готова");
            break;
        }
        catch (Exception ex)
        {
            app.Logger.LogWarning("БД ще недоступна (спроба {Attempt}/30): {Msg}", attempt, ex.Message);
            Thread.Sleep(2000);
        }
    }
}

app.UseCors();
app.MapControllers();
app.MapGet("/", () => "KeywordGraph API працює. Дивіться /api/analysis");

app.Run();
