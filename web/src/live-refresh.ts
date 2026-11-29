import { Unauthorized } from "./api/http";

export type RefreshView = (signal: AbortSignal) => Promise<boolean>;
export type WatchView = (refresh: RefreshView) => void;

const REFRESH_INTERVAL_MS = 15_000;

// Один запрос на открытую страницу. Скрытая вкладка не опрашивает сервер, а после
// возвращения или восстановления связи читает последнее состояние через API.
export function startLiveRefresh(refresh: RefreshView, changed: () => void, unauthorized: () => void): () => void {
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
      if (await refresh(controller.signal) && !controller.signal.aborted) changed();
    } catch (error) {
      if (!controller.signal.aborted && error instanceof Unauthorized) unauthorized();
      // При временной ошибке существующие карточки и черновики остаются на экране.
    } finally {
      running = false;
      schedule();
    }
  }

  document.addEventListener("visibilitychange", run);
  window.addEventListener("online", run);
  schedule();
  return () => {
    controller.abort();
    clearTimeout(timer);
    document.removeEventListener("visibilitychange", run);
    window.removeEventListener("online", run);
  };
}
