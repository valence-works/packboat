using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Nuplane.Portal.Persistence;

// Run by tests/protected-distribution.mjs, which passes its temporary reader grant over stdin.
using var input = await JsonDocument.ParseAsync(Console.OpenStandardInput());
var proof = input.RootElement;
string Read(string key) => proof.GetProperty(key).GetString()!;
var endpoint = new Uri(Read("endpoint"));
if (!endpoint.IsLoopback || endpoint.Scheme != "https") throw new InvalidDataException("A loopback TLS registry is required.");
using var trusted = X509Certificate2.CreateFromPem(Read("ca"));
using var handler = new SocketsHttpHandler { AllowAutoRedirect = false };
handler.SslOptions.CertificateChainPolicy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust,
    RevocationMode = X509RevocationMode.NoCheck, CustomTrustStore = { trusted } };
using var http = new HttpClient(handler);
var connection = new ContainerRegistryReleases.Connection(http, endpoint, Read("reader"));
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
var digest = Read("published");
var tagged = await connection.ReadAsync(Read("candidate"), deadline.Token);
var pinned = await connection.ReadAsync(digest, deadline.Token);
if (tagged?.Digest != digest || pinned?.Digest != digest || !tagged.Content.SequenceEqual(pinned.Content))
    throw new InvalidDataException("Publication and exact manifest bytes differ.");
using var manifest = JsonDocument.Parse(pinned.Content);
if (manifest.RootElement.GetProperty("config").GetProperty("digest").GetString() != Read("config"))
    throw new InvalidDataException("The published config differs from the local source image.");
using var config = await connection.ReadConfigAsync(Read("config"), http, deadline.Token);
if (config.RootElement.GetProperty("os").GetString() + "/" + config.RootElement.GetProperty("architecture").GetString() != Read("platform"))
    throw new InvalidDataException("The protected image platform differs from its source.");
