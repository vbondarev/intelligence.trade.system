"""Reduce diagnostic container logs to an allowlist of HTTP events."""
import json
import re
import sys
from urllib.parse import urlsplit

PATHS = frozenset((
    "/", "/app", "/account/login", "/account/web-login", "/account/web-login/continue",
    "/bff/auth/login", "/bff/auth/login/continue", "/bff/auth/login/error", "/bff/auth/session",
    "/connect/authorize", "/connect/token", "/signin-oidc",
))
STAMP = re.compile(r"^(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d+)?Z)\s+")
NGINX = re.compile(r'"(GET|POST|HEAD) (\S+) HTTP/[\d.]+" ([1-5]\d\d)\b')
ASPNET = re.compile(r"Request finished HTTP/[\d.]+ (GET|POST|HEAD) (\S+) - ([1-5]\d\d)\b")

service = sys.argv[1]
if service not in {"identity", "bff", "frontend"}:
    sys.exit(2)
pattern = NGINX if service == "frontend" else ASPNET
for line in sys.stdin:
    stamp, match = STAMP.match(line), pattern.search(line)
    if not stamp or not match:
        continue
    method, target, status = match.groups()
    try:
        path = urlsplit(target).path
    except ValueError:
        continue
    if path in PATHS:
        print(json.dumps({
            "time": stamp[1], "service": service, "method": method,
            "path": path, "status": int(status),
        }))
