"""Настоящие досье о компаниях на временном стенде (#189). Запускает dossier-check.sh внутри контейнера SearXNG стенда.

Аргументы — номера вакансий hh.ru. Страница вакансии читается, вакансия импортируется в пустую базу, досье собирается через API.
"""
import html, json, os, re, sys, time, urllib.error, urllib.request

API = os.environ.get("CHECK_API", "http://api:8080")
UA = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/159.0.0.0 Safari/537.36"
direct = urllib.request.build_opener(urllib.request.ProxyHandler({}))
cookie = ""


def call(method, path, body=None):
    global cookie
    request = urllib.request.Request(API + path, None if body is None else json.dumps(body).encode(), {"Content-Type": "application/json", "Cookie": cookie}, method=method)
    try:
        with direct.open(request, timeout=300) as response:
            if response.headers.get_all("Set-Cookie"):
                cookie = "; ".join(c.split(";")[0] for c in response.headers.get_all("Set-Cookie"))
            text = response.read().decode()
            return json.loads(text) if text else None
    except urllib.error.HTTPError as e:
        return {"error": f"{e.code}: {e.read().decode()[:400]}"}


def vacancy(number):
    page = urllib.request.urlopen(urllib.request.Request(f"https://hh.ru/vacancy/{number}", headers={"User-Agent": UA, "Accept-Language": "ru"}), timeout=30).read().decode()
    start = page.index(">", page.index('id="HH-Lux-InitialState"')) + 1
    v = json.loads(html.unescape(page[start:page.index("</", start)]))["vacancyView"]["vacancyFull"]["vacancy"]
    text = html.unescape(re.sub(r"<[^>]+>", " ", re.sub(r"</p>|<br[^>]*>|<li>", "\n", v["description"])))
    return {"id": str(number), "title": v["name"], "company": v["company"]["name"], "area": v["area"]["name"], "description": text}


login = call("POST", "/api/auth/login", {"email": os.environ["CHECK_EMAIL"], "password": os.environ["CHECK_PASSWORD"]})
if login and "error" in login:
    sys.exit(f"вход: {login['error']}")
cards = []
for number in sys.argv[1:]:
    cards.append(vacancy(number))
    time.sleep(4)
call("PUT", "/api/searches", {"name": "check", "query": "C#", "enabled": False})
imported = call("POST", "/api/import", {"search": "check", "vacancies": cards})
print("импорт:", json.dumps(imported, ensure_ascii=False)[:300])
providers = call("GET", "/api/llm/providers")
names = [p["name"] for p in providers.get("providers", [])]
print("подключения:", [(p["name"], p["model"], p["available"]) for p in providers.get("providers", [])],
      "| по умолчанию:", [(d["connection"] or {}).get("model") for d in providers.get("defaults", []) if d["task"] == "Organizations"])
# Модель сервера по умолчанию, затем каждое подключение, которое можно выбрать; CHECK_MODELS — только названные через запятую
only = [m.strip() for m in os.environ.get("CHECK_MODELS", "").split(",") if m.strip()]
for choice in only or [None, *names]:
    saved = call("PUT", "/api/profile/llm", {"choices": {"Organizations": choice}})
    if saved and "error" in saved:
        print("выбор модели:", choice, saved["error"])
        continue
    for card in cards:
        started = time.time()
        profile = call("POST", "/api/organizations/research", {"name": card["company"]})
        print(f"\n===== {card['company']} | {choice or 'по умолчанию'} | {time.time() - started:.0f} с")
        if "error" in profile:
            print("НЕ СОБРАНО:", profile["error"])
        else:
            print("модель:", profile["model"])
            print(profile["text"])
            for i, source in enumerate(profile["sources"], 1):
                print(f"[{i}] {source['title']} — {source['url']}")
        time.sleep(5)
calls = call("GET", "/api/llm/calls?purpose=organization-research&take=50")
items = calls if isinstance(calls, list) else (calls or {}).get("items", [])
print("\nтокены:", [(c.get("model"), c.get("promptTokens"), c.get("completionTokens"), c.get("error")) for c in items])
