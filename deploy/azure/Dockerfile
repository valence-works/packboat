# syntax=docker/dockerfile:1
FROM node:22-bookworm-slim AS web
WORKDIR /source
COPY src/Web/package*.json ./
RUN npm ci
COPY src/Web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0-noble AS build
SHELL ["/bin/bash", "-c"]
ARG TARGETARCH
WORKDIR /source
COPY . .
# Publishing for one platform leaves out the native libraries of the others.
RUN dotnet publish src/Portal -c Release -a "$TARGETARCH" --no-self-contained -o /publish/portal \
 && dotnet publish src/Worker -c Release -a "$TARGETARCH" --no-self-contained -o /publish/worker \
 && dotnet publish src/Runner -c Release -a "$TARGETARCH" --no-self-contained -o /publish/runner
# Lists the .NET and web packages in each image, with their licenses. The programs added below have theirs in /usr/share/doc.
RUN --mount=type=bind,from=web,source=/source,target=/web \
    dotnet build tools/ThirdPartyNotices -c Release -o /notices \
 && notices() { dotnet /notices/Packboat.ThirdPartyNotices.dll "/publish/$1/THIRD-PARTY-NOTICES.txt" --packages "/publish/$1/$2.deps.json" "${@:3}" && cp LICENSE "/publish/$1/"; } \
 && notices portal Nuplane.Portal --web /web \
 && notices worker Nuplane.Portal.Worker \
 && notices runner Nuplane.Portal.Runner \
 && mkdir -p /publish/portal/wwwroot && cp /publish/portal/THIRD-PARTY-NOTICES.txt /publish/portal/wwwroot/

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble AS portal
WORKDIR /app
COPY --from=build /publish/portal/ ./
COPY --from=web /source/dist/ ./wwwroot/
USER $APP_UID
ENTRYPOINT ["dotnet", "Nuplane.Portal.dll"]

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble AS pulumi
ARG TARGETARCH
ARG PULUMI_VERSION=3.278.0
RUN apt-get update && apt-get install -y --no-install-recommends ca-certificates curl \
 && cd /tmp \
 && case "$TARGETARCH" in amd64) pulumi_arch=x64 ;; arm64) pulumi_arch=arm64 ;; *) exit 1 ;; esac \
 && archive="pulumi-v${PULUMI_VERSION}-linux-${pulumi_arch}.tar.gz" \
 && curl -fsSLO "https://get.pulumi.com/releases/sdk/${archive}" \
 && curl -fsSL "https://get.pulumi.com/releases/sdk/pulumi-${PULUMI_VERSION}-checksums.txt" | grep " ${archive}$" | sha256sum --check \
 && tar -xzf "$archive" -C /usr/local/bin --strip-components=1 pulumi/pulumi
ENV PULUMI_HOME=/opt/pulumi
RUN pulumi plugin install resource azure 6.40.2 && pulumi plugin install resource azure-native 3.32.2

FROM golang:1-bookworm AS pulumi-licenses
COPY deploy/azure/go-licenses.sh /tools/
COPY deploy/azure/licenses/ /tools/licenses/
RUN --mount=type=bind,from=pulumi,source=/,target=/pulumi \
    cd /pulumi/opt/pulumi/plugins \
 && /tools/go-licenses.sh /licenses/pulumi /pulumi/usr/local/bin/pulumi "github.com/pulumi/pulumi/pkg/v3@$(/pulumi/usr/local/bin/pulumi version)" \
 && /tools/go-licenses.sh /licenses/pulumi-resource-azure resource-azure-v*/pulumi-resource-azure "github.com/pulumi/pulumi-azure/sdk/v6@$(basename resource-azure-v* | cut -d - -f 3)" \
 && /tools/go-licenses.sh /licenses/pulumi-resource-azure-native resource-azure-native-v*/pulumi-resource-azure-native "github.com/pulumi/pulumi-azure-native@$(basename resource-azure-native-v* | cut -d - -f 4)+incompatible"

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble AS worker
RUN apt-get update && apt-get install -y --no-install-recommends ca-certificates curl skopeo && rm -rf /var/lib/apt/lists/*
COPY --from=pulumi /usr/local/bin/pulumi /usr/local/bin/pulumi
COPY --from=pulumi --chown=$APP_UID /opt/pulumi /opt/pulumi
COPY --from=pulumi-licenses /licenses/ /usr/share/doc/
ENV PULUMI_HOME=/opt/pulumi
WORKDIR /app
COPY --from=build /publish/worker/ ./
USER $APP_UID
ENTRYPOINT ["dotnet", "Nuplane.Portal.Worker.dll"]

FROM docker:28-cli AS docker-tools

FROM golang:1-bookworm AS docker-licenses
COPY deploy/azure/go-licenses.sh /tools/
COPY deploy/azure/licenses/ /tools/licenses/
RUN --mount=type=bind,from=docker-tools,source=/usr/local,target=/docker \
    docker=/docker/bin/docker buildx=/docker/libexec/docker/cli-plugins/docker-buildx \
 && /tools/go-licenses.sh /licenses/docker "$docker" "github.com/docker/cli@v$("$docker" --version | sed 's/Docker version \([^,]*\),.*/\1/')+incompatible" vendor.mod \
 && /tools/go-licenses.sh /licenses/docker-buildx "$buildx" "github.com/docker/buildx@$(go version -m "$buildx" | awk '$1 == "mod" { print $3 }')"
# The docker program also contains the C library of Alpine.
RUN cp -r /tools/licenses/musl /licenses/docker/

FROM mcr.microsoft.com/dotnet/sdk:10.0-noble AS runner
RUN apt-get update && apt-get install -y --no-install-recommends skopeo && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=docker-tools /usr/local/bin/docker /usr/local/bin/docker
COPY --from=docker-tools /usr/local/libexec/docker/cli-plugins/docker-buildx /usr/local/libexec/docker/cli-plugins/docker-buildx
COPY --from=docker-licenses /licenses/ /usr/share/doc/
COPY --from=build /publish/runner/ ./
