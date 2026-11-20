let removeArrowListener;

export function watchArrows(dotnetReference) {
  removeArrowListener?.();
  const handleKeyDown = (event) => {
    if (event.key !== "ArrowLeft" && event.key !== "ArrowRight") return;
    if (event.target?.closest?.("input, textarea, select, [contenteditable='true'], [role='textbox'], [role='tab']")) return;

    event.preventDefault();
    void dotnetReference.invokeMethodAsync("CycleFromKeyboardAsync", event.key === "ArrowLeft" ? -1 : 1);
  };

  window.addEventListener("keydown", handleKeyDown);
  removeArrowListener = () => window.removeEventListener("keydown", handleKeyDown);
}

export function stopWatchingArrows() {
  removeArrowListener?.();
  removeArrowListener = undefined;
}
