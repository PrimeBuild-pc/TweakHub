const motion = matchMedia("(prefers-reduced-motion: no-preference) and (hover: hover) and (pointer: fine)");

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
    if (!motion.matches || event.pointerType !== "mouse") return;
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
  window.addEventListener("resize", reset);
  window.addEventListener("scroll", reset, { passive: true });
}
