import { Unauthorized } from "./api/http";

export type RefreshView = (signal: AbortSignal) => Promise<boolean>;
export type WatchView = (refresh: RefreshView) => void;

const REFRESH_INTERVAL_MS = 15_000;

// Один запрос на открытую страницу. Скрытая вкладка не опрашивает сервер, а после
// возвращения или восстановления связи читает последнее состояние через API.
// stale(true) — обновить не удалось, данные на экране могли устареть; stale(false) — снова свежие.
export function startLiveRefresh(refresh: RefreshView, changed: () => void, unauthorized: () => void,
  stale: (value: boolean) => void = () => {}): () => void {
  const controller = new AbortController();
  let timer: ReturnType<typeof setTimeout> | undefined;
  let running = false;

  function schedule() {
    if (!controller.signal.aborted && !document.hidden && navigator.onLine)
      timer = setTimeout(run, REFRESH_INTERVAL_MS);
  }

  async function run() {
    clearTimeout(timer);
    if (controller.signal.aborted || running || document.hidden || !navigator.onLine) return;
    running = true;
    try {
      const updated = await refresh(controller.signal);
      if (controller.signal.aborted) return;
      stale(false);
      if (updated) changed();
    } catch (error) {
      if (controller.signal.aborted) return;
      if (error instanceof Unauthorized) unauthorized();
      else stale(true);
      // При временной ошибке существующие карточки и черновики остаются на экране.
    } finally {
      running = false;
      schedule();
    }
  }

  const offline = () => stale(true);

  document.addEventListener("visibilitychange", run);
  window.addEventListener("offline", offline);
  window.addEventListener("online", run);
  schedule();
  return () => {
    controller.abort();
    stale(false);
    clearTimeout(timer);
    document.removeEventListener("visibilitychange", run);
    window.removeEventListener("online", run);
    window.removeEventListener("offline", offline);
  };
}
