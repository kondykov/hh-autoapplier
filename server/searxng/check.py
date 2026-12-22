# Пробные запросы внутри контейнера SearXNG: выдача и отказы движков. Запускает check.sh
import json,time,urllib.parse,urllib.request
qs=['"Ингосстрах" отзывы сотрудников о работодателе','"Ингосстрах" компания новости Москва','"ФОДЖИН" отзывы сотрудников о работодателе','"ФОДЖИН" компания новости Таганрог','"Нанотроника" отзывы сотрудников о работодателе','"Нанотроника" компания новости Москва']
for q in qs:
    t=time.time()
    try: d=json.load(urllib.request.urlopen('http://127.0.0.1:8080/search?format=json&language=ru&q='+urllib.parse.quote(q),timeout=40))
    except Exception as e: print('ERR',q,e); continue
    print('##',q,'n=%d %.1fs'%(len(d['results']),time.time()-t),'fail=',d['unresponsive_engines'])
    for r in d['results'][:6]: print(' -',r.get('engines'),r['url'][:110],'|',r['title'][:70],'|',(r.get('content') or '')[:160].replace('\n',' '))
    time.sleep(6)
