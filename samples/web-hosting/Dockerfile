FROM node:24-alpine@sha256:deb5d6677935319519001805859a80efb24b45a7e9e291f574809f3b938eba6f AS base
WORKDIR /app
COPY --chmod=0644 server.mjs styles.css ./
USER node
EXPOSE 8080
CMD ["node", "server.mjs"]

FROM base AS cafe
COPY --chmod=0644 cafe.html ./index.html
ENV WEBSITE=cafe RELEASE=1

FROM cafe AS cafe-next
ENV RELEASE=2

FROM base AS cycles
COPY --chmod=0644 cycles.html ./index.html
ENV WEBSITE=cycles RELEASE=1
