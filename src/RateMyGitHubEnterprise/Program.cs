using Microsoft.AspNetCore.ResponseCompression;
using RateMyGitHubEnterprise.Components;
using RateMyGitHubEnterprise.Services;
using RateMyGitHubEnterprise.Services.GitHub;

var builder = WebApplication.CreateBuilder(args);

// GitHub:ApiUrl points at GitHub Enterprise Cloud by default; see the README for data residency and Server.
var github = builder.Configuration.GetSection("GitHub").Get<GitHubOptions>() ?? new GitHubOptions();
builder.Services.AddSingleton(github);
builder.Services.AddHttpClient("github", client => client.Timeout = TimeSpan.FromSeconds(100));

builder.Services.AddResponseCompression(opts =>
{
    opts.EnableForHttps = true;
    opts.Providers.Add<BrotliCompressionProvider>();
    opts.Providers.Add<GzipCompressionProvider>();
});

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddSignalR(options =>
{
    options.KeepAliveInterval = TimeSpan.FromSeconds(15);
    options.ClientTimeoutInterval = TimeSpan.FromSeconds(180);
    options.MaximumReceiveMessageSize = 512 * 1024;
});

// Token: GitHub:Token, then GH_TOKEN / GITHUB_TOKEN, then the GitHub CLI (gh auth token).
builder.Services.AddSingleton<IGitHubTokenProvider, GitHubTokenProvider>();
builder.Services.AddSingleton<IGitHubApi, GitHubApi>();
builder.Services.AddSingleton<GitHubDiscoveryService>();
builder.Services.AddScoped<SessionState>();
builder.Services.AddScoped<GheFlowService>();

var app = builder.Build();

app.UseResponseCompression();
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseStaticFiles();
app.UseAntiforgery();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

app.Run();
