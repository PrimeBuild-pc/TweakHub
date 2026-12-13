const siteMotion = (() => {
  const preference = matchMedia("(prefers-reduced-motion: reduce)");
  const root = document.documentElement;
  const control = document.querySelector("[data-motion-control]");
  const select = control.querySelector("select");
  const key = "primebuild-pages-motion";
  let choice = "system";

  function apply(value) {
    choice = ["on", "off"].includes(value) ? value : "system";
    select.value = choice;
    select.options[0].textContent = preference.matches ? "System (reduced)" : "System (on)";
    const enabled = choice === "on" || (choice === "system" && !preference.matches);
    if (root.dataset.motion === (enabled ? "on" : "off")) return;
    root.dataset.motion = enabled ? "on" : "off";
    document.dispatchEvent(new Event("sitemotionchange"));
  }

  try {
    choice = localStorage.getItem(key);
  } catch {
    // The control still works when storage is disabled.
  }
  apply(choice);
  control.hidden = false;
  select.addEventListener("change", () => {
    apply(select.value);
    try {
      localStorage.setItem(key, choice);
    } catch {
      // Keep the choice for this page visit.
    }
  });
  preference.addEventListener("change", () => apply(choice));
  window.addEventListener("storage", (event) => {
    if (event.key === key || event.key === null) apply(event.newValue);
  });

  return {
    get enabled() {
      return root.dataset.motion === "on";
    },
    onChange(listener) {
      document.addEventListener("sitemotionchange", listener);
    },
  };
})();

const motion = matchMedia("(hover: hover) and (pointer: fine)");

for (const stage of document.querySelectorAll("[data-tilt]")) {
  let frame = 0;
  let bounds;

  function reset() {
    cancelAnimationFrame(frame);
    frame = 0;
    bounds = undefined;
    stage.style.removeProperty("--tilt-x");
    stage.style.removeProperty("--tilt-y");
  }

  stage.parentElement.addEventListener("pointermove", (event) => {
    if (!siteMotion.enabled || !motion.matches || event.pointerType !== "mouse") return;
    if (!bounds) bounds = stage.parentElement.getBoundingClientRect();

    const x = (event.clientX - bounds.left) / bounds.width - 0.5;
    const y = (event.clientY - bounds.top) / bounds.height - 0.5;
    cancelAnimationFrame(frame);
    frame = requestAnimationFrame(() => {
      stage.style.setProperty("--tilt-x", `${(-y * 14).toFixed(2)}deg`);
      stage.style.setProperty("--tilt-y", `${(x * 18).toFixed(2)}deg`);
    });
  });
  stage.parentElement.addEventListener("pointerleave", reset);
  motion.addEventListener("change", reset);
  siteMotion.onChange(reset);
  window.addEventListener("resize", reset);
  window.addEventListener("scroll", reset, { passive: true });
}
