(() => {
    const header = document.querySelector('.show-top');
    const updateHeader = () => header.classList.toggle('is-scrolled', window.scrollY > 16);
    window.addEventListener('scroll', updateHeader, { passive: true });
    updateHeader();

    // Retain fragment links and access to every collection without JavaScript.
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
        };
        more.addEventListener('click', () => {
            const expand = cards[8].hidden;
            setExpanded(expand);
            if (expand) {
                cards[8].querySelector('a').focus({ preventScroll: true });
                cards[8].scrollIntoView({ block: 'nearest' });
            } else {
                rangeNav.querySelector('.is-selected').focus({ preventScroll: true });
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

    const fallback = new URL('../images/phone_hero_3d.png', document.currentScript.src).href;
    document.querySelectorAll('.show-stories img, .orbit-art img').forEach(img => {
        const replace = () => {
            if (img.src !== fallback) img.src = fallback;
        };
        img.addEventListener('error', replace, { once: true });
        if (img.complete && !img.naturalWidth) replace();
    });

    document.querySelectorAll('.show-picture img, .brand-row img, .fd-mega img').forEach(img => {
        function sizeImage() {
            // The imported landscape thumbnails have a large uniform margin around the device.
            if (img.naturalWidth === 300 && img.naturalHeight === 169)
                img.classList.add('is-padded');
        }
        function unavailable() {
            img.hidden = true;
            if (img.closest('.show-picture')) {
                const notice = document.createElement('small');
                notice.textContent = 'Đang cập nhật ảnh';
                img.parentElement.append(notice);
            }
        }
        img.addEventListener('load', sizeImage, { once: true });
        img.addEventListener('error', unavailable, { once: true });
        if (img.complete) img.naturalWidth ? sizeImage() : unavailable();
    });

    // Draw two streams of amber light behind the rotating banner.
    const canvas = document.getElementById('orbit-dust');
    const context = canvas.getContext('2d');
    if (!context) return;
    const motion = matchMedia('(prefers-reduced-motion: reduce)');
    const toggle = document.querySelector('[data-carousel-toggle]');
    const lights = ['255,181,45', '255,221,112', '255,128,23', '255,245,208'].map(rgb => {
        const sprite = document.createElement('canvas');
        sprite.width = sprite.height = 48;
        const ctx = sprite.getContext('2d');
        const glow = ctx.createRadialGradient(24, 24, 0, 24, 24, 24);
        glow.addColorStop(0, '#fffde5');
        glow.addColorStop(.14, 'rgb(' + rgb + ')');
        glow.addColorStop(.27, 'rgba(' + rgb + ',.56)');
        glow.addColorStop(.57, 'rgba(' + rgb + ',.12)');
        glow.addColorStop(1, 'rgba(' + rgb + ',0)');
        ctx.fillStyle = glow;
        ctx.fillRect(0, 0, 48, 48);
        return sprite;
    });
    let width, height, compact, mid, points, frame, previous, elapsed = 0;
    let inView = true, paused = false;
    let targetX = 0, targetY = 0, shiftX = 0, shiftY = 0;
    function draw() {
        context.clearRect(0, 0, width, height);
        const t = elapsed / 1000;
        const amplitude = compact ? width * .33 : height * .36;
        shiftX += (targetX - shiftX) * .09;
        shiftY += (targetY - shiftY) * .09;
        for (const point of points) {
            const progress = (point.offset + t * point.speed) % 1;
            const u = compact ? progress * 1.1 - .05 : .22 + progress * .82;
            const phase = (u - (compact ? .51 : .59)) * (compact ? 7 : 8.8) + .32 * Math.sin(t * .45);
            const wave = Math.sin(phase + point.lane + point.spread);
            const x = u * width + shiftX * point.depth;
            const y = mid + amplitude * (wave * point.side + point.spread * 1.8) + shiftY * point.depth;
            const size = point.size * (compact ? .75 : 1);
            const fade = compact ? .95 : Math.min(1, progress * 3.3);
            context.globalAlpha = fade * (.75 + .25 * Math.sin(t * point.spark + point.offset * 700));
            context.drawImage(point.sprite, x - size / 2, y - size / 2, size, size);
        }
        context.globalAlpha = 1;
    }
    function resize() {
        const ratio = Math.min(window.devicePixelRatio || 1, 1.5);
        width = canvas.clientWidth;
        height = canvas.clientHeight;
        compact = width <= 700;
        mid = compact ? height - canvas.parentElement.querySelector('.orbit-art').clientHeight / 2 - 67 : height * .52;
        canvas.width = Math.round(width * ratio);
        canvas.height = Math.round(height * ratio);
        context.setTransform(ratio, 0, 0, ratio, 0, 0);
        context.globalCompositeOperation = 'lighter';
        points = Array.from({ length: compact ? 1250 : Math.min(4100, width * 2.65) }, (_, i) => ({
            offset: Math.random(), speed: .012 + Math.random() * .023,
            spread: (Math.random() - .5) * (.11 + Math.pow(Math.random(), 4) * .88),
            lane: (i % 3 - 1) * .13, side: i % 2 ? 1 : -1,
            size: 3 + Math.pow(Math.random(), 3) * 12 + (i % 47 ? 0 : 19),
            depth: Math.random() * 2, spark: 1 + Math.random() * 3,
            sprite: lights[Math.floor(Math.random() * lights.length)]
        }));
        draw();
    }
    function tick(now) {
        if (now - previous >= 32) {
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
        }
    }
    canvas.parentElement.addEventListener('pointermove', event => {
        if (event.pointerType !== 'mouse' || paused) return;
        targetX = (event.clientX / width - .5) * 28;
        targetY = (event.clientY / height - .5) * 24;
    });
    if (toggle) new MutationObserver(updateMotion).observe(toggle, { attributes: true, attributeFilter: ['aria-pressed'] });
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
