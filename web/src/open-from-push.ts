// Клик по уведомлению (#185): service worker просит открытое окно перейти в раздел. Есть несохранённый ввод — отказ,
// и раздел откроется в новом окне. Ввод считается с последней отрисовки раздела
export function openFromPush(view: HTMLElement, navigate: (path: string) => void, signedIn: () => boolean) {
  let edited = false;
  view.addEventListener("input", () => { edited = true; });
  return {
    rendered: () => { edited = false; },
    onMessage: (event: MessageEvent) => {
      if (event.data?.type !== "open" || typeof event.data.path !== "string") return;
      const accepted = signedIn() && !edited;
      if (accepted) navigate(event.data.path);
      event.ports[0]?.postMessage(accepted);
    },
  };
}
