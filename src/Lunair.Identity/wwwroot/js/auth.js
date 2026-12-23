// Optional extras for the sign-in pages. Everything works without this script.
(() => {
    // Animates the moon from the previous page's phase to this one.
    const moon = document.getElementById('moon-phase');
    if (moon) {
        const end = Number(moon.dataset.phase);
        let start = end;
        try {
            start = Number(sessionStorage.getItem('moon-phase') ?? end);
            sessionStorage.setItem('moon-phase', end);
        } catch { /* Storage can be blocked: skip the animation. */ }

        if (start !== end && !matchMedia('(prefers-reduced-motion: reduce)').matches) {
            const draw = (k) => moon.setAttribute('d',
                `M320 8 A312 312 0 0 1 320 632 A${(312 * Math.abs(1 - 2 * k)).toFixed(1)} 312 0 0 ${k < 0.5 ? 0 : 1} 320 8 Z`);
            let began;
            const step = (now) => {
                began ??= now;
                const progress = Math.min(1, (now - began) / 900);
                draw(start + (end - start) * (1 - Math.pow(1 - progress, 3)));
                if (progress < 1) requestAnimationFrame(step);
            };
            draw(start);
            requestAnimationFrame(step);
        }
    }

    const toggle = document.querySelector('[data-toggle-password]');
    if (toggle) {
        const input = document.getElementById(toggle.dataset.togglePassword);
        toggle.hidden = false;
        toggle.addEventListener('click', () => {
            const show = input.type === 'password';
            input.type = show ? 'text' : 'password';
            toggle.textContent = show ? 'Hide' : 'Show';
            toggle.setAttribute('aria-label', show ? 'Hide password' : 'Show password');
        });
    }
})();
