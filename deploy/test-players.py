"""100 pretend players connect at once and each keep a question open, like the plugin does. For test-setup.sh.

It talks to the server directly, not through Caddy, and gives every player their own internet address. The server only
believes that header from its own machine.
"""

import http.client
import json
import secrets
import sys
import time

PLAYERS, WORLD = 100, 40


def letters(n):
    return "".join(chr(97 + int(d)) for d in str(n))


def call(player, method, path, body=None, wait=True):
    connection = http.client.HTTPConnection("127.0.0.1", 5210, timeout=20)
    headers = {"Authorization": f"Bearer {player['key']}", "X-Forwarded-For": player["address"], "Content-Type": "application/json"}
    connection.request(method, path, json.dumps(body) if body else None, headers)
    if not wait:
        return connection
    answer = connection.getresponse()
    text = answer.read()
    if answer.status >= 300:
        sys.exit(f"{method} {path}: {answer.status} {text!r}")
    return json.loads(text) if text else None


players = [{"key": secrets.token_hex(32).upper(), "address": f"10.0.{n // 250}.{n % 250 + 1}", "name": f"Player X{letters(n)}"}
           for n in range(PLAYERS)]
held = []
for player in players:
    call(player, "POST", "/v1/register")
    player["id"] = call(player, "POST", "/v1/character", {"name": player["name"], "world": WORLD})["id"]
for player in players:
    version = call(player, "GET", f"/v1/state/{player['id']}")["version"]
    held.append(call(player, "GET", f"/v1/state/{player['id']}?version={version}", wait=False))
print(f"{len(held)} players connected", flush=True)
time.sleep(float(sys.argv[1]))
