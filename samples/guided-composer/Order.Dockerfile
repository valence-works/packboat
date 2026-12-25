# Build from samples/ with --target order-desk or --target dispatch-board.
FROM eclipse-mosquitto:2.0 AS mqtt
FROM node:24-alpine AS web
WORKDIR /app
COPY --from=mqtt /usr/lib/libmosquitto.so* /usr/lib/
COPY guided-composer/board.html ./
ENV BROKER_HOST="" BROKER_PORT=""
EXPOSE 8080

FROM web AS order-desk
COPY harbor-notes/package.json harbor-notes/package-lock.json ./
RUN npm ci --omit=dev --ignore-scripts --no-fund --no-audit
COPY --from=mqtt /usr/bin/mosquitto_pub /usr/bin/
RUN mosquitto_pub --help | grep -q mosquitto_pub
COPY guided-composer/desk.mjs ./
ENV MONGO_HOST="" MONGO_USER="" MONGO_PASSWORD="" MONGO_DATABASE=""
EXPOSE 9090
USER node
CMD ["node", "desk.mjs"]

FROM web AS dispatch-board
COPY --from=mqtt /usr/lib/libcjson.so* /usr/lib/
COPY --from=mqtt /usr/bin/mosquitto_sub /usr/bin/
RUN mosquitto_sub --help | grep -q mosquitto_sub
COPY guided-composer/dispatch.mjs ./
USER node
CMD ["node", "dispatch.mjs"]
