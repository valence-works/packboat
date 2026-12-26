#!/usr/bin/env bash
# Runs a command, and Docker with it, on a network where nothing else listens. Some GitHub runners have a program of GitHub itself on
# port 443, which the runner needs to find other servers. Packboat rightly refuses to install next to such a program.
# It restarts Docker, which stays on that network until the machine restarts, so run it on a machine that you can throw away.
#
# Usage: tests/own-network.sh <command> [argument...]
set -euo pipefail

name=packboat
outside=198.18.0.1
inside=198.18.0.2
dns=$(awk '$1 == "nameserver" && $2 ~ /^[0-9.]+$/ && $2 !~ /^127\./ { print $2; exit }' /run/systemd/resolve/resolv.conf)
[[ -n $dns ]] || { echo "No name server outside this machine in /run/systemd/resolve/resolv.conf" >&2; exit 1; }
within=(sudo nsenter "--net=/run/netns/$name")

sudo ip netns add "$name"
sudo ip link add "$name" type veth peer name eth0 netns "$name"
sudo ip address add "$outside/30" dev "$name"
sudo ip link set "$name" up
"${within[@]}" ip link set lo up
"${within[@]}" ip address add "$inside/30" dev eth0
"${within[@]}" ip link set eth0 up
"${within[@]}" ip route add default via "$outside"

# The way out, as for a container.
sudo sysctl --quiet net.ipv4.ip_forward=1
sudo iptables --insert FORWARD --in-interface "$name" --jump ACCEPT
sudo iptables --insert FORWARD --out-interface "$name" --match conntrack --ctstate RELATED,ESTABLISHED --jump ACCEPT
sudo iptables --table nat --append POSTROUTING --source "$inside" ! --out-interface "$name" --jump MASQUERADE

# The machine asks a program on itself for the addresses of other servers, and that one isn't here. Its questions go to the real name server.
"${within[@]}" sysctl --quiet net.ipv4.conf.all.route_localnet=1
for protocol in udp tcp; do
  "${within[@]}" iptables --table nat --append OUTPUT --destination 127.0.0.0/8 --protocol "$protocol" --dport 53 --jump DNAT --to-destination "$dns"
done
"${within[@]}" iptables --table nat --append POSTROUTING --out-interface eth0 --jump MASQUERADE

# Docker opens the ports of containers, and containerd starts the ones without a network of their own.
# They keep sharing their mounts, because containerd has to see the files that Docker prepares for a container.
for service in containerd docker; do
  sudo mkdir -p "/run/systemd/system/$service.service.d"
  printf '[Service]\nNetworkNamespacePath=/run/netns/%s\nPrivateMounts=no\n' "$name" |
    sudo tee "/run/systemd/system/$service.service.d/own-network.conf" > /dev/null
done
sudo systemctl daemon-reload
sudo systemctl stop docker.service docker.socket
sudo systemctl restart containerd
sudo systemctl start docker.socket docker.service

exec sudo --preserve-env env "PATH=$PATH" "HOME=$HOME" nsenter "--net=/run/netns/$name" \
  setpriv --reuid "$(id -u)" --regid "$(id -g)" --init-groups "$@"
