# The build context is the portable output of dotnet publish.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine@sha256:9dd98219c969bce690111b002347724bbcb903c4604ec3bd09b452ed640b816a AS app
WORKDIR /app
COPY . .
# The isolated cluster harness uses umask 077. Keep published files root-owned and readable.
RUN chmod -R a+rX /app
USER $APP_UID
ENTRYPOINT ["dotnet","Orders.dll"]

FROM app AS orders-api
EXPOSE 8080
ENV ORDERS_ROLE=api

FROM app AS orders-worker
ENV ORDERS_ROLE=worker

FROM rabbitmq:4-alpine@sha256:7238c0fb55d0f18f338b675113e8d09222a2bf9749cd3bccc74e88a8fae99151 AS rabbitmq
ENV RABBITMQ_DEFAULT_USER=application
RUN printf '%s\n' 'default_user_tags.administrator = false' 'loopback_users.guest = true' > /etc/rabbitmq/conf.d/90-orders.conf
USER rabbitmq

FROM redis:8-alpine@sha256:7c001f908c1ff6b7cb87fabf75dce17abea4de0f4a4a1e26d94a43a7c2a4ddb2 AS redis
USER redis
# Use stdin for configuration so credentials stay out of process arguments.
ENTRYPOINT ["sh","-ec","test -n \"$REDIS_PASSWORD\"; encoded=$(printf %s \"$REDIS_PASSWORD\" | od -An -v -tx1 | tr -d ' \\n' | sed 's/../\\\\x&/g'); printf 'requirepass \"%s\"\\n' \"$encoded\" | exec redis-server - --save '' --appendonly no --maxmemory \"$CACHE_MB\"mb --maxmemory-policy allkeys-lru"]
