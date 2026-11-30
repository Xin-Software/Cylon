using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Cylon.Frontend;
using Cylon.Frontend.Api;
using Cylon.Frontend.WorkItems;
using MudBlazor.Services;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

builder.Services.AddScoped(sp => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });
builder.Services.AddScoped<CylonApiClient>();
builder.Services.AddScoped<WorkItemViewState>();
builder.Services.AddMudServices();

await builder.Build().RunAsync();
