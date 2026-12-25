"""Install the disposable local Docker profile for the qualified Core pilot."""
import argparse
import base64
import json
from pathlib import Path
import secrets
import subprocess

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("installation", type=Path)
root = parser.parse_args().installation
preset = json.loads((root / "intent.json").read_bytes())["preset"]
if preset["id"] != "pilot.elsa/core":
    parser.error("Choose the installed Core pilot.")
key = subprocess.run(["openssl", "genpkey", "-algorithm", "RSA", "-pkeyopt", "rsa_keygen_bits:2048"],
                     check=True, capture_output=True)
der = subprocess.run(["openssl", "pkcs8", "-topk8", "-nocrypt", "-outform", "DER"],
                     input=key.stdout, check=True, capture_output=True)
features = "CShells__Shells__default__Features__"
password = "Local1!" + secrets.token_hex(16)
management = secrets.token_hex(32)
profile = dict(preset=preset["id"], revision=preset["revision"], targets=[
    dict(id="server", port=8080, readiness="/health/ready", environment={
        "ASPNETCORE_ENVIRONMENT": "Development",
        "Logging__LogLevel__Microsoft.EntityFrameworkCore.Database.Command": "Warning",
        "Elsa__ModuleManagement__ApiKey": management,
        "Cors__AllowedOrigins__0": "{url:studio}",
        features + "FoundationIdentityAspNetCoreIdentity__AllowedReturnUrlOrigins__2": "{url:studio}",
        features + "FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__SeedAdminPassword": password,
        features + "FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__IsDevelopmentOrDemo": "true",
        features + "WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence__RecoveryContinuationSigningKey": secrets.token_hex(32),
        features + "FoundationIdentityOpenIddict__SigningKey": base64.b64encode(der.stdout).decode("ascii"),
        features + "FoundationIdentityOpenIddict__EncryptionKey": secrets.token_hex(32)
    }),
    dict(id="studio", port=8080, readiness="/", environment={
        "Studio__BackendBaseUrl": "{url:server}",
        "Studio__BackendServerBaseUrl": "{internal:server}",
        "Studio__BackendModuleManagementApiKey": management
    })
])
path = root / "local-deployment.json"
path.touch(mode=0o600, exist_ok=False)
path.write_text(json.dumps(profile, indent=2))
password_file = root / "local-admin-password.txt"
password_file.touch(mode=0o600, exist_ok=False)
password_file.write_text(password + "\n")
print("Installed local development settings. Keep local-deployment.json and local-admin-password.txt private.")
