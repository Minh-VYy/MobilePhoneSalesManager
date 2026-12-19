(() => {
    const header = document.querySelector('.show-top');
    const progressEl = document.getElementById('ink-scroll-progress');
    const themeLabel = document.querySelector('[data-theme-label]');
    const motion = matchMedia('(prefers-reduced-motion: reduce)');

    // 1. Sticky header state + 2px vermilion scroll progress bar (GPU scaleX)
    let scrollRaf = 0;
    const syncScroll = () => {
        scrollRaf = 0;
        if (header) header.classList.toggle('is-scrolled', window.scrollY > 18);
        if (progressEl) {
            const max = Math.max(1, document.documentElement.scrollHeight - window.innerHeight);
            const ratio = Math.min(1, Math.max(0, window.scrollY / max));
            progressEl.style.transform = `scaleX(${ratio.toFixed(4)})`;
        }
    };
    window.addEventListener('scroll', () => {
        if (!scrollRaf) scrollRaf = requestAnimationFrame(syncScroll);
    }, { passive: true });
    window.addEventListener('resize', syncScroll, { passive: true });
    syncScroll();

    // Sync Ink / Dark theme switch label
    const syncThemeLabel = () => {
        if (!themeLabel) return;
        const isDark = document.documentElement.getAttribute('data-theme') === 'dark';
        themeLabel.textContent = isDark ? 'Thủy Mặc' : 'Bản tối';
    };
    syncThemeLabel();
    new MutationObserver(syncThemeLabel).observe(document.documentElement, {
        attributes: true, attributeFilter: ['data-theme']
    });

    // 2. Interactive Rotated-Diamond Accordion (02 / Chuẩn mực PhoneStore)
    document.querySelectorAll('[data-ink-accordion]').forEach(acc => {
        const items = [...acc.querySelectorAll('.ink-acc-item')];
        items.forEach(item => {
            const btn = item.querySelector('.ink-acc-trigger');
            const panel = item.querySelector('.ink-acc-panel');
            const toggle = item.querySelector('.ink-acc-toggle');
            if (!btn || !panel) return;
            btn.addEventListener('click', () => {
                const opening = !item.classList.contains('is-open');
                items.forEach(other => {
                    const oBtn = other.querySelector('.ink-acc-trigger');
                    const oPanel = other.querySelector('.ink-acc-panel');
                    const oTog = other.querySelector('.ink-acc-toggle');
                    const active = other === item && opening;
                    other.classList.toggle('is-open', active);
                    if (oBtn) oBtn.setAttribute('aria-expanded', String(active));
                    if (oPanel) oPanel.hidden = !active;
                    if (oTog) oTog.textContent = active ? '−' : '+';
                });
            });
        });
    });

    // 3. Subtle 3D perspective mouse-tilt on Flagship Spotlight Parchment Frames
    if (!motion.matches && matchMedia('(pointer: fine)').matches) {
        document.querySelectorAll('[data-tilt-card]').forEach(card => {
            const frame = card.querySelector('.ink-parchment-frame');
            if (!frame) return;
            card.addEventListener('pointermove', e => {
                const r = card.getBoundingClientRect();
                const nx = (e.clientX - r.left) / r.width - 0.5;
                const ny = (e.clientY - r.top) / r.height - 0.5;
                frame.style.transform = `rotateY(${(nx * 7).toFixed(2)}deg) rotateX(${(-ny * 6).toFixed(2)}deg)`;
            });
            card.addEventListener('pointerleave', () => {
                frame.style.transform = '';
            });
        });
    }

    // 4. Copy Hotline + Back-to-Top button
    document.querySelectorAll('[data-copy-text]').forEach(btn => {
        btn.addEventListener('click', async () => {
            const text = btn.getAttribute('data-copy-text') || '';
            try {
                await navigator.clipboard.writeText(text);
                if (typeof showToast === 'function') showToast('Đã sao chép hotline ' + text);
            } catch (_) {
                if (typeof showToast === 'function') showToast('Hotline: ' + text);
            }
        });
    });
    const backTop = document.getElementById('ink-back-top');
    if (backTop) {
        backTop.addEventListener('click', () => {
            window.scrollTo({ top: 0, behavior: motion.matches ? 'auto' : 'smooth' });
        });
    }

    // 5. Collection Tabs & Expandable Grids (retain hash navigation without JS)
    const tabs = [...document.querySelectorAll('[data-range]')];
    const panels = [...document.querySelectorAll('[data-collection]')];
    const rangeNav = document.querySelector('.range-nav');
    function selectRange(tab) {
        tabs.forEach(link => {
            link.classList.toggle('is-selected', link === tab);
            if (link === tab) link.setAttribute('aria-current', 'true');
            else link.removeAttribute('aria-current');
        });
        panels.forEach(panel => panel.hidden = panel.dataset.collection !== tab.dataset.range);
        syncScroll();
    }
    function restoreRange() {
        const target = tabs.find(t => t.hash === location.hash);
        if (target) {
            selectRange(target);
            rangeNav.scrollIntoView({ block: 'start', behavior: 'instant' });
        } else if (tabs.length) selectRange(tabs[0]);
    }
    for (const panel of panels) {
        const cards = [...panel.querySelectorAll('.show-grid > li')];
        if (cards.length <= 8) continue;
        const more = document.createElement('button');
        more.type = 'button';
        more.className = 'show-more';
        more.setAttribute('aria-controls', panel.id);
        more.setAttribute('aria-expanded', 'false');
        const setExpanded = expanded => {
            cards.slice(8).forEach(card => card.hidden = !expanded);
            more.textContent = expanded ? 'Thu gọn' : 'Xem thêm ' + (cards.length - 8) + ' sản phẩm';
            more.setAttribute('aria-expanded', String(expanded));
            syncScroll();
        };
        more.addEventListener('click', () => {
            const expand = cards[8].hidden;
            setExpanded(expand);
            if (expand) {
                cards[8].querySelector('a')?.focus({ preventScroll: true });
                cards[8].scrollIntoView({ block: 'nearest' });
            } else {
                rangeNav.querySelector('.is-selected')?.focus({ preventScroll: true });
                rangeNav.scrollIntoView({ block: 'start' });
            }
        });
        setExpanded(false);
        panel.append(more);
    }
    tabs.forEach(tab => tab.addEventListener('click', event => {
        if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
        event.preventDefault();
        selectRange(tab);
        history.replaceState(null, '', tab.hash);
    }));
    restoreRange();
    window.addEventListener('hashchange', restoreRange);

    // 6. Resilient image fallbacks
    const fallback = new URL('../images/phone_hero_3d.png', document.currentScript.src).href;
    document.querySelectorAll('.show-stories img, .orbit-art img').forEach(img => {
        const replace = () => { if (img.src !== fallback) img.src = fallback; };
        img.addEventListener('error', replace, { once: true });
        if (img.complete && !img.naturalWidth) replace();
    });
    document.querySelectorAll('.show-picture img, .ink-parchment-frame img, .brand-row img, .fd-mega img').forEach(img => {
        function sizeImage() {
            if (img.naturalWidth === 300 && img.naturalHeight === 169) img.classList.add('is-padded');
        }
        function unavailable() {
            if (img.hidden) return;
            img.hidden = true;
            if (img.closest('.show-picture, .ink-parchment-frame')) {
                const notice = document.createElement('small');
                notice.textContent = 'Đang cập nhật ảnh';
                img.parentElement.append(notice);
            }
        }
        img.addEventListener('load', sizeImage, { once: true });
        img.addEventListener('error', unavailable, { once: true });
        if (img.complete) img.naturalWidth ? sizeImage() : unavailable();
    });

    // 7. Ambient Hero Canvas — Gold/Ink Calligraphy Mist in Ink Edition; Amber Streams in Dark Mode
    const canvas = document.getElementById('orbit-dust');
    const context = canvas?.getContext('2d');
    if (!context) return;
    const toggle = document.querySelector('[data-carousel-toggle]');
    const makeSprites = (palette) => palette.map(rgb => {
        const sprite = document.createElement('canvas');
        sprite.width = sprite.height = 48;
        const ctx = sprite.getContext('2d');
        const glow = ctx.createRadialGradient(24, 24, 0, 24, 24, 24);
        glow.addColorStop(0, `rgba(${rgb}, .92)`);
        glow.addColorStop(0.28, `rgba(${rgb}, .42)`);
        glow.addColorStop(0.65, `rgba(${rgb}, .08)`);
        glow.addColorStop(1, `rgba(${rgb}, 0)`);
        ctx.fillStyle = glow;
        ctx.fillRect(0, 0, 48, 48);
        return sprite;
    });
    const inkSprites = makeSprites(['187,136,59', '184,50,33', '22,47,49', '230,191,114']);
    const darkSprites = makeSprites(['255,181,45', '255,221,112', '255,128,23', '255,245,208']);

    let width, height, compact, mid, points = [], frame, previous, elapsed = 0;
    let inView = true, paused = false;
    let targetX = 0, targetY = 0, shiftX = 0, shiftY = 0;

    function draw() {
        const isDark = document.documentElement.getAttribute('data-theme') === 'dark';
        const sprites = isDark ? darkSprites : inkSprites;
        context.globalCompositeOperation = isDark ? 'lighter' : 'source-over';
        context.clearRect(0, 0, width, height);
        const t = elapsed / 1000;
        const amplitude = compact ? width * 0.28 : height * 0.30;
        shiftX += (targetX - shiftX) * 0.08;
        shiftY += (targetY - shiftY) * 0.08;
        const alphaBase = isDark ? 0.85 : 0.32;
        for (const pt of points) {
            const progress = (pt.offset + t * pt.speed) % 1;
            const u = compact ? progress * 1.1 - 0.05 : 0.14 + progress * 0.86;
            const phase = (u - 0.56) * 7.2 + 0.3 * Math.sin(t * 0.42);
            const wave = Math.sin(phase + pt.lane + pt.spread);
            const x = u * width + shiftX * pt.depth;
            const y = mid + amplitude * (wave * pt.side + pt.spread * 1.6) + shiftY * pt.depth;
            const size = pt.size * (compact ? 0.72 : 1);
            const fade = Math.min(1, progress * 3) * Math.min(1, (1 - progress) * 4);
            context.globalAlpha = fade * alphaBase * (0.65 + 0.35 * Math.sin(t * pt.spark + pt.offset * 600));
            context.drawImage(sprites[pt.spriteIdx], x - size / 2, y - size / 2, size, size);
        }
        context.globalAlpha = 1;
    }

    function resize() {
        const ratio = Math.min(window.devicePixelRatio || 1, 1.5);
        width = canvas.clientWidth;
        height = canvas.clientHeight;
        compact = width <= 760;
        mid = height * 0.50;
        canvas.width = Math.round(width * ratio);
        canvas.height = Math.round(height * ratio);
        context.setTransform(ratio, 0, 0, ratio, 0, 0);
        const count = compact ? 180 : 420;
        points = Array.from({ length: count }, (_, i) => ({
            offset: Math.random(),
            speed: 0.008 + Math.random() * 0.014,
            spread: (Math.random() - 0.5) * 0.65,
            lane: (i % 3 - 1) * 0.14,
            side: i % 2 ? 1 : -1,
            size: 5 + Math.pow(Math.random(), 2) * 14,
            depth: Math.random() * 1.6,
            spark: 0.8 + Math.random() * 2.2,
            spriteIdx: i % 4
        }));
        draw();
    }

    function tick(now) {
        if (now - previous >= 34) {
            elapsed += Math.min(now - previous, 80);
            previous = now;
            draw();
        }
        frame = requestAnimationFrame(tick);
    }

    function updateMotion() {
        cancelAnimationFrame(frame);
        paused = motion.matches || toggle?.getAttribute('aria-pressed') === 'true';
        document.body.classList.toggle('motion-paused', paused);
        if (!paused && !document.hidden && inView) {
            previous = performance.now();
            frame = requestAnimationFrame(tick);
        } else {
            draw();
        }
    }

    canvas.parentElement.addEventListener('pointermove', event => {
        if (event.pointerType !== 'mouse' || paused) return;
        targetX = (event.clientX / width - 0.5) * 22;
        targetY = (event.clientY / height - 0.5) * 18;
    });
    if (toggle) new MutationObserver(updateMotion).observe(toggle, { attributes: true, attributeFilter: ['aria-pressed'] });
    new MutationObserver(draw).observe(document.documentElement, { attributes: true, attributeFilter: ['data-theme'] });
    document.addEventListener('visibilitychange', updateMotion);
    motion.addEventListener('change', updateMotion);
    new IntersectionObserver(([entry]) => {
        inView = entry.isIntersecting;
        updateMotion();
    }).observe(canvas);
    new ResizeObserver(resize).observe(canvas);
    resize();
    updateMotion();
})();
