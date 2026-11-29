#!/usr/bin/env bash
# 给一个租户域名接上公网 HTTPS：确保有一张单主机证书，并在 ft-web-subdomains 上补齐
# 该主机名的 tls 条目与精确 rule（ingress-nginx 只为精确 host 建独立 server 块并挂证书）。
#
# 逐名签发是过渡手段：letsencrypt-prod 只配了 http01 solver，签不了 *.ft.datawalk.cn
# 泛域名（要 DNS-01 + DNS 凭据，见 ft-web-subdomains.yaml 开头与开发计划的任务 #34）。
# 泛域名证书落地后，这条 ingress 的 tls 整段换成一张泛域名 secret 即可，本脚本随之退役。
#
# 在节点上跑（需要 kubectl 与 fasttunnel 命名空间权限）：
#   ./ft-web-domain.sh dev--acme.ft.datawalk.cn
# 幂等：主机名已有证书就复用（沿用它的 secret 名），ingress 已登记就只打印结论。
set -euo pipefail

NAMESPACE="${NAMESPACE:-fasttunnel}"
INGRESS="${INGRESS:-ft-web-subdomains}"
SERVICE="${SERVICE:-fasttunnel}"
PORT="${PORT:-1270}"
ISSUER="${ISSUER:-letsencrypt-prod}"

host="${1:?用法: $0 <完整主机名>}"
case "$host" in
    *[!a-z0-9.-]*) echo "主机名必须是小写 ASCII：$host" >&2; exit 1 ;;
esac
label="${host%%.*}"
name="ft-web-$label"

reuse="$(kubectl -n "$NAMESPACE" get certificate -o json | python3 -c '
import json, sys
for cert in json.load(sys.stdin)["items"]:
    if sys.argv[1] in (cert["spec"].get("dnsNames") or []):
        print(cert["metadata"]["name"], cert["spec"]["secretName"])
        break' "$host")"

if [ -n "$reuse" ]; then
    read -r name secret <<< "$reuse"
    echo "复用证书 $name（secret $secret）"
else
    secret="$name-tls"
    kubectl -n "$NAMESPACE" apply -f - <<EOF
apiVersion: cert-manager.io/v1
kind: Certificate
metadata:
  name: $name
  namespace: $NAMESPACE
spec:
  secretName: $secret
  issuerRef:
    name: $ISSUER
    kind: ClusterIssuer
  dnsNames:
    - $host
EOF
fi

patch="$(kubectl -n "$NAMESPACE" get ingress "$INGRESS" -o json | python3 -c '
import json, sys
host, secret, service, port = sys.argv[1], sys.argv[2], sys.argv[3], int(sys.argv[4])
ingress = json.load(sys.stdin)
spec = ingress["spec"]
tls = spec.setdefault("tls", [])
rules = spec["rules"]
if any(host in (entry.get("hosts") or []) for entry in tls) and any(rule.get("host") == host for rule in rules):
    sys.exit(0)
for entry in tls:
    if entry.get("secretName") == secret and host not in (entry.get("hosts") or []):
        entry["hosts"].append(host)
        break
else:
    tls.append({"hosts": [host], "secretName": secret})
path = {"path": "/", "pathType": "Prefix",
        "backend": {"service": {"name": service, "port": {"number": port}}}}
for rule in rules:
    if rule.get("host") == host:
        rule["http"] = {"paths": [path]}
        break
else:
    rules.insert(0, {"host": host, "http": {"paths": [path]}})
ingress.pop("status", None)
meta = ingress["metadata"]
for key in ("creationTimestamp", "managedFields", "resourceVersion", "uid", "generation"):
    meta.pop(key, None)
meta["annotations"] = {k: v for k, v in (meta.get("annotations") or {}).items()
                       if k != "kubectl.kubernetes.io/last-applied-configuration"}
print(json.dumps({"apiVersion": ingress["apiVersion"], "kind": ingress["kind"],
                  "metadata": meta, "spec": spec}))
' "$host" "$secret" "$SERVICE" "$PORT")"

if [ -z "$patch" ]; then
    echo "ingress $INGRESS 已登记 $host"
else
    printf '%s' "$patch" | kubectl apply -f -
    echo "已为 $host 补上 ingress 精确 rule 与 tls（secret $secret）"
fi
echo "签发进度：kubectl -n $NAMESPACE get certificate $name -o wide"
