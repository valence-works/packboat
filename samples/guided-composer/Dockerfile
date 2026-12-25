# The local pilot exercises normal OCI images. The portal never supplies a command.
FROM eclipse-mosquitto:2.0 AS mosquitto
USER mosquitto
CMD ["mosquitto", "-c", "/mosquitto-no-auth.conf"]

FROM eclipse-mosquitto:2.0 AS orders
USER mosquitto
CMD ["sh", "-ec", "while :; do mosquitto_pub -h \"$BROKER_HOST\" -p \"$BROKER_PORT\" -V mqttv5 -t orders/placed/v1 -q 1 -r -m order-17 || true; sleep 6; done"]

FROM eclipse-mosquitto:2.0 AS shipping
USER mosquitto
CMD ["sh", "-ec", "while :; do mosquitto_sub -h \"$BROKER_HOST\" -p \"$BROKER_PORT\" -V mqttv5 -t orders/placed/v1 -q 1 -F '%q:%r:%t:%p' || true; sleep 2; done"]

FROM emqx/emqx:5.8.8 AS emqx
ENV EMQX_DASHBOARD__LISTENERS__HTTP__BIND=0 EMQX_TELEMETRY__ENABLE=false
