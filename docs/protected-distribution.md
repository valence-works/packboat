# Protected image distribution

Packboat published and retrieved a known image through a TLS registry bound to loopback. A publishing identity had pull and push access to one repository. A separate reader had pull access to the same repository. The registry enforced both identities' signed repository grants. [Issue #48](https://github.com/valence-works/packboat/issues/48)

## Reproduce the proof

From the repository root, run `node tests/protected-distribution.mjs` with Docker, skopeo, OpenSSL, tar, Node 22 and .NET 10 available. The fixture starts Distribution 2.8.3 and a temporary token issuer on ephemeral loopback ports. It generates short-lived grants and temporary credentials, then removes the registry, volume, source image tag, keys, auth files and retrieved bytes. The JSON result contains artifact identifiers and HTTP status codes. [Test](../tests/protected-distribution.mjs)

The source image contains the registry executable and configuration copied from the pinned upstream image. The test saves its archive, publishes a candidate through skopeo and reads the immutable digest from the publication result. Packboat's manifest reader resolves both the candidate tag and exact digest with the reader grant. Its config reader checks the referenced image config. A second pull checks every descriptor's byte length and SHA-256, compares the downloaded configuration byte for byte with the source archive, and compares each expanded layer with the source image's filesystem digest. [Source fixture](../tests/registry-image.mjs) · [Worker publication commands](../src/Worker/RegistryPublisher.cs) · [Production read path](../src/Persistence/ContainerRegistryReleases.cs) · [Protected reader check](../tests/ProtectedReaderCheck/Program.cs)

## Recorded local run

On 2 December 2026 the test used Docker 29.8.2 and skopeo 1.25.2. The source platform was `linux/arm64`.

| Evidence | Observed value |
| --- | --- |
| Source image | `registry:2@sha256:a3d8aaa63ed8681a604f1dea0aa03f100d5895b6a58ace528858a7b332415373` |
| Repository | `packboat/known-image` |
| Published candidate | `candidate-d960c89902d64d78b6eed1db44946695` |
| Published and retrieved manifest | `sha256:03c680887bd7bc6529550f54a50adf99580c075b8e02317b3c8197f3f7df570e` |
| Source and retrieved config | `sha256:11601aed35c611ce146b1cbae020fabc14b289525b70f08c0882dc03d2d92487` |
| Verified filesystem layers | 2 |
| Anonymous manifest read | 401 |
| Reader requesting another repository's manifest | 401 |
| Reader requesting pull and push, then attempting a manifest write | 401. A subsequent authorized read of the attempted tag returned 404. |
| Publisher requesting a grant for another repository, then attempting a blob upload | 401 |

The candidate name is unique per run. Each run compares its own archive with its retrieved image. The test added to the SQLite CI lane launches the registry independently of the portal database. [Workflow](../.github/workflows/first-slice.yml)

## Requirements for a shared development registry

Configure an explicit repository namespace and a trusted HTTPS endpoint for the registry and its token service. Give the publishing workload pull and push access to the authorized repository, restrict runtime identities to pull, and deny anonymous access. Scope the registry grant to its issuer, registry audience, authorized repository, actions and expiry. The test issuer intersects the requested actions with each account's permissions. It supplies test identities locally. A shared installation needs its own managed identities or credential references, trust roots, private network access and renewal procedure. [Distribution token authentication](https://distribution.github.io/distribution/spec/auth/jwt/) · [OCI distribution specification](https://github.com/opencontainers/distribution-spec/blob/main/spec.md)

Record the source build or archive identity, platform, destination and returned manifest digest. Verify the same digest at retrieval and retain that immutable reference for deployment. Packboat's current managed Azure path exchanges the configured workload credential for a repository grant. This fixture exercises the worker's archive-copy contract and production content readers. Cloud credential exchange, billing, shared registry creation, artifact signing and publisher identity attestation require separate evidence. [Managed and configured registry paths](../src/Persistence/ContainerRegistryReleases.cs) · [Publication implementation](../src/Worker/RegistryPublisher.cs)
