# Two independent local deployments

On Packboat base `e5e911e`, the signed-in SQLite test deployed MongoDB 8.0 from Docker Hub and [Harbor Notes](../../../samples/harbor-notes/README.md) from an organization-scoped loopback registry. Both Linux ARM64 containers ran on the same local Docker bridge. The app used the reviewed name `mongodb` and internal port 27017. In a separate interactive preview the database also worked without any published port.

- [Desktop](services-1360.png) and [375px](services-375.png) show separate status and selection. Keyboard selection, a direct history link and reload were exercised. Secret values were absent from the returned review and launch records. Logs stayed hidden for these two containers.
- [A note saved in MongoDB](notes-app.png) survived reload and an independent application restart. The application reported the database outage, stayed running and read the same note when the database restarted. The browser then removed just the application and checked MongoDB was still running. Replacing the database container with the original named volume also preserved an authenticated test document.
- [The test](../../../tests/container-services.mjs) checked duplicate service and volume rejection, other-organization denial, a mismatched lifecycle action, tampering, retry and stale dependency rejection. The original standalone HTTP deployment still passed.

The solution build, web build, OCI registry checks, and `npm --prefix src/Web run test:e2e -- Sqlite --docker-hub` passed. Docker had exhausted its default network pools. The browser run used `PACKBOAT_PILOT_SUBNET_SERVICES` with a dedicated free subnet. The runner verified bridge ownership. Successful automatic allocation from Docker’s default pool remains unverified on this machine. The .NET build reported the existing Microsoft.Bcl.Cryptography 10.0.2 advisory and Aspire CLI bundle warning.

This pilot uses one workspace network with separate deployment lifecycles. It provides no automatic ordering, credential propagation, network isolation between services in one workspace, or hosted deployment.
