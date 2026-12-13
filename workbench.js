const workNav = document.querySelector("[data-work-nav]");
const workLinks = [...workNav.querySelectorAll("a")];
const workPanels = [...document.querySelectorAll("[data-work-panel]")];

function showSection(id) {
  const panel = workPanels.find(candidate => candidate.id === id);
  if (!panel) return;
  for (const candidate of workPanels) candidate.hidden = candidate !== panel;
  for (const link of workLinks) {
    if (link.hash === `#${id}`) link.setAttribute("aria-current", "location");
    else link.removeAttribute("aria-current");
  }
  return panel;
}

workNav.addEventListener("click", event => {
  const link = event.target.closest("a");
  if (!link || event.defaultPrevented || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
  const panel = showSection(link.hash.slice(1));
  if (!panel) return;
  event.preventDefault();
  if (location.hash !== link.hash) history.pushState(null, "", link.hash);
  panel.querySelector("h3").focus({ preventScroll: true });
  const bounds = panel.getBoundingClientRect();
  if (bounds.top < 0 || bounds.top > innerHeight * 0.65) panel.scrollIntoView({ block: "start" });
});

function showFromLocation() {
  const panel = showSection(location.hash.slice(1));
  if (panel) panel.scrollIntoView({ block: "start" });
  else if (!location.hash || location.hash === "#workbench") showSection(workPanels[0].id);
}

showSection(location.hash.slice(1)) || showSection(workPanels[0].id);
window.addEventListener("hashchange", showFromLocation);

for (const stage of document.querySelectorAll("[data-work-screens]")) {
  const choices = stage.querySelector("[data-screen-options]");
  if (!choices) continue;
  const shots = [...stage.querySelectorAll("[data-work-shot]")];
  const buttons = shots.map((shot, index) => {
    const button = document.createElement("button");
    button.type = "button";
    button.textContent = shot.dataset.label;
    button.addEventListener("click", () => selectShot(index));
    choices.append(button);
    return button;
  });

  function selectShot(selected) {
    shots.forEach((shot, index) => {
      shot.hidden = index !== selected;
      buttons[index].setAttribute("aria-pressed", index === selected);
    });
  }

  selectShot(0);
  choices.hidden = false;
}

const plan = document.querySelector("[data-plan]");
const processorLimit = plan.querySelector("#processor-limit");
const processorValue = plan.querySelector("[data-plan-value]");
const limits = { ac: "100", dc: "80" };

function updateProcessorValue() {
  processorValue.value = `${processorLimit.value}%`;
}

plan.addEventListener("change", event => {
  if (event.target.name !== "source") return;
  processorLimit.value = limits[event.target.value];
  updateProcessorValue();
});
plan.addEventListener("submit", event => event.preventDefault());
processorLimit.addEventListener("input", () => {
  limits[plan.elements.source.value] = processorLimit.value;
  updateProcessorValue();
});
plan.hidden = false;
