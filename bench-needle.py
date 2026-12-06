"""Hide a code in a long prompt and ask for it back. usage: bench-needle.py <base url> <entries> <model id>"""
import json, random, sys, time, urllib.request, urllib.error

url, n_entries, model = sys.argv[1], int(sys.argv[2]), sys.argv[3]
NEEDLE = "MAGENTA-7193-OTTER"
rng = random.Random(7)
words = ("river market signal copper lantern harvest orbit ledger meadow engine canyon velvet archive thunder "
         "pilgrim quartz harbor falcon garden mirror").split()
lines = [f"Entry {i}: " + " ".join(rng.choice(words) for _ in range(12)) + "." for i in range(n_entries)]
lines.insert(int(n_entries * 0.37), f"Note: the vault access code is {NEEDLE}.")
prompt = "\n".join(lines) + "\n\nWhat is the vault access code mentioned in the notes above? Reply with the code only."
body = {"model": model, "max_tokens": 2048, "messages": [{"role": "user", "content": prompt}], "reasoning_effort": "low"}
req = urllib.request.Request(url + "/v1/chat/completions", json.dumps(body).encode(), {"Content-Type": "application/json"})
opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))  # the system proxy hangs long requests
start = time.time()
try:
    reply = json.load(opener.open(req, timeout=3600))
except urllib.error.HTTPError as e:
    sys.exit(f"HTTP {e.code} {e.read()[:500]!r}")
except (urllib.error.URLError, TimeoutError) as e:
    sys.exit(f"no reply from {url}: {e}")
content = reply["choices"][0]["message"].get("content") or ""
print("secs", round(time.time() - start, 1), "prompt_tokens", reply.get("usage", {}).get("prompt_tokens"))
found = NEEDLE in content
print("found" if found else "MISSED", repr(content[:200]))
sys.exit(0 if found else 1)
