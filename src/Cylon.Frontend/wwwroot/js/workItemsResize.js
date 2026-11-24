(() => {
    const selector = '.work-items-divider';
    const resize = (divider, requested) => {
        const workspace = divider.parentElement;
        const min = 240;
        const max = Math.max(min, workspace.clientWidth - 332);
        const width = Math.min(max, Math.max(min, requested));
        workspace.style.setProperty('--explorer-width', `${width}px`);
        divider.setAttribute('aria-valuemin', String(min));
        divider.setAttribute('aria-valuemax', String(max));
        divider.setAttribute('aria-valuenow', String(Math.round(width)));
    };
    document.addEventListener('focusin', event => {
        const divider = event.target.closest(selector);
        if (divider) resize(divider, divider.previousElementSibling.getBoundingClientRect().width);
    });
    document.addEventListener('keydown', event => {
        const divider = event.target.closest(selector);
        if (!divider || !['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key)) return;
        event.preventDefault();
        const current = divider.previousElementSibling.getBoundingClientRect().width;
        const requested = event.key === 'Home' ? 0 : event.key === 'End' ? Infinity :
            current + (event.key === 'ArrowRight' ? 16 : -16);
        resize(divider, requested);
    });
    document.addEventListener('pointerdown', event => {
        const divider = event.target.closest(selector);
        if (!divider || event.button !== 0) return;
        event.preventDefault();
        divider.setPointerCapture(event.pointerId);
        const startX = event.clientX;
        const startWidth = divider.previousElementSibling.getBoundingClientRect().width;
        const move = moveEvent => resize(divider, startWidth + moveEvent.clientX - startX);
        const finish = () => {
            divider.removeEventListener('pointermove', move);
            divider.removeEventListener('lostpointercapture', finish);
        };
        divider.addEventListener('pointermove', move);
        divider.addEventListener('lostpointercapture', finish);
    });
})();
