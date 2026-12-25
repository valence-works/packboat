using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Packboat.Tests.Support;

internal sealed class HostEnvironment(string name) : IHostEnvironment
{
    public string EnvironmentName { get; set; } = name;
    public string ApplicationName { get; set; } = "Packboat.Tests";
    public string ContentRootPath { get; set; } = "";
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}
