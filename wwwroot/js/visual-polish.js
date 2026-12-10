(() => {
    const reducedMotion = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    const finePointer = window.matchMedia && window.matchMedia('(pointer: fine)').matches;
    const isAdmin = document.body.classList.contains('admin-body');

    /* ── 1. POINTER SPECULAR REFRACTION, 3D HERO TILT & SUBTLE MAGNETIC CTAs ── */
    if (!reducedMotion && finePointer) {
        const glassSelector = '.ps-perk-item, .cat-product-card, .product-card, .flash-card, .news-card, .news-card-item, .promo-card, .p-card, .phone-gallery, .phone-buy-panel, .phone-related-card';
        let activeCard = null;
        let rafId = 0;
        let lastX = 0;
        let lastY = 0;

        document.addEventListener('pointermove', (event) => {
            const card = event.target instanceof Element ? event.target.closest(glassSelector) : null;
            if (!card) return;
            activeCard = card;
            lastX = event.clientX;
            lastY = event.clientY;
            if (rafId) return;
            rafId = requestAnimationFrame(() => {
                rafId = 0;
                if (!activeCard) return;
                const rect = activeCard.getBoundingClientRect();
                activeCard.style.setProperty('--mx', `${(lastX - rect.left).toFixed(1)}px`);
                activeCard.style.setProperty('--my', `${(lastY - rect.top).toFixed(1)}px`);
            });
        }, { passive: true });

        const heroStage = document.querySelector('.ps-hero__stage');
        const phoneWrap = heroStage?.querySelector('.ps-phone-wrap');
        if (heroStage && phoneWrap) {
            let tiltRaf = 0;
            heroStage.addEventListener('pointermove', (e) => {
                if (tiltRaf) return;
                tiltRaf = requestAnimationFrame(() => {
                    tiltRaf = 0;
                    const rect = heroStage.getBoundingClientRect();
                    const nx = ((e.clientX - rect.left) / rect.width - 0.5) * 2;
                    const ny = ((e.clientY - rect.top) / rect.height - 0.5) * 2;
                    phoneWrap.style.transform = `perspective(950px) rotateY(${(nx * 3.4).toFixed(2)}deg) rotateX(${(-ny * 3.4).toFixed(2)}deg)`;
                });
            }, { passive: true });

            heroStage.addEventListener('pointerleave', () => {
                phoneWrap.style.transform = '';
            });
        }

        // Gentle magnetic micro-pull (±2.5px max) on primary CTAs & theme button
        const magneticEls = document.querySelectorAll('.storefront-body .store-action, .storefront-body .ps-theme-btn');
        magneticEls.forEach((el) => {
            let magRaf = 0;
            el.addEventListener('pointermove', (e) => {
                if (magRaf) return;
                magRaf = requestAnimationFrame(() => {
                    magRaf = 0;
                    const r = el.getBoundingClientRect();
                    const dx = ((e.clientX - r.left) / r.width - 0.5) * 5;
                    const dy = ((e.clientY - r.top) / r.height - 0.5) * 4;
                    el.style.transform = `translate3d(${dx.toFixed(1)}px, ${(dy - 1.5).toFixed(1)}px, 0)`;
                });
            }, { passive: true });
            el.addEventListener('pointerleave', () => {
                el.style.transform = '';
            });
        });
    }

    /* ── 2. SCROLL PROGRESS HAIRLINE & FLOATING BACK-TO-TOP PILL (STOREFRONT) ── */
    if (!isAdmin) {
        const bar = document.createElement('div');
        bar.className = 'vp-scroll-progress';
        bar.setAttribute('aria-hidden', 'true');
        document.body.appendChild(bar);

        const backTop = document.createElement('button');
        backTop.type = 'button';
        backTop.className = 'vp-back-top';
        backTop.setAttribute('aria-label', 'Lên đầu trang');
        backTop.title = 'Lên đầu trang';
        backTop.innerHTML = '<i class="fa-solid fa-arrow-up" aria-hidden="true"></i>';
        backTop.addEventListener('click', () => {
            window.scrollTo({ top: 0, behavior: reducedMotion ? 'auto' : 'smooth' });
        });
        document.body.appendChild(backTop);

        let scrollRaf = 0;
        const syncScrollUI = () => {
            scrollRaf = 0;
            const y = window.scrollY || document.documentElement.scrollTop || 0;
            const max = Math.max(1, document.documentElement.scrollHeight - window.innerHeight);
            const ratio = Math.min(1, Math.max(0, y / max));
            bar.style.transform = `scaleX(${ratio.toFixed(4)})`;
            bar.classList.toggle('is-active', y > 24 && max > 200);
            backTop.classList.toggle('is-visible', y > 480);
        };

        window.addEventListener('scroll', () => {
            if (!scrollRaf) scrollRaf = requestAnimationFrame(syncScrollUI);
        }, { passive: true });
        syncScrollUI();
    }

    /* ── 3. CALM STAGGERED SCROLL REVEAL CHOREOGRAPHY (STOREFRONT + ADMIN) ── */
    if (!reducedMotion && 'IntersectionObserver' in window) {
        const revealSelectors = isAdmin
            ? '.overview-metric, .admin-card'
            : '.ps-section-head, .ps-perk-item, .news-card, .news-card-item, .related-news-card, .promo-card, .phone-editorial-specs, .article-cover, .article-lead, .article-cta, .auth-panel';

        const targets = Array.from(document.querySelectorAll(revealSelectors)).filter(
            (el) => !el.hasAttribute('data-rv') && !el.classList.contains('product-card-reveal')
        );

        if (targets.length) {
            const parentCounters = new WeakMap();
            const vh = window.innerHeight || 800;

            const observer = new IntersectionObserver((entries, obs) => {
                entries.forEach((entry) => {
                    if (!entry.isIntersecting) return;
                    const el = entry.target;
                    el.classList.add('is-in');
                    obs.unobserve(el);
                    const delayMs = parseInt(el.style.getPropertyValue('--vp-delay'), 10) || 0;
                    window.setTimeout(() => el.classList.add('is-settled'), 560 + delayMs);
                });
            }, { threshold: 0.06, rootMargin: '0px 0px -24px 0px' });

            targets.forEach((el) => {
                const parent = el.parentElement || document.body;
                const idx = parentCounters.get(parent) || 0;
                parentCounters.set(parent, idx + 1);
                const delay = Math.min(idx, 5) * 52;
                el.style.setProperty('--vp-delay', `${delay}ms`);
                el.classList.add('vp-reveal');

                const rect = el.getBoundingClientRect();
                if (rect.top < vh * 0.94) {
                    requestAnimationFrame(() => {
                        el.classList.add('is-in');
                        window.setTimeout(() => el.classList.add('is-settled'), 560 + delay);
                    });
                } else {
                    observer.observe(el);
                }
            });
        }

        // Clear entrance transition-delay on product cards once visible so hover is instant
        const productCards = document.querySelectorAll('.cat-product-card, .product-card');
        if (productCards.length && 'MutationObserver' in window) {
            const settleObserver = new MutationObserver((mutations) => {
                mutations.forEach((m) => {
                    const el = m.target;
                    if (el instanceof Element && el.classList.contains('product-card-visible') && !el.classList.contains('is-settled')) {
                        const delayMs = parseInt(el.style.getPropertyValue('--product-delay'), 10) || 0;
                        window.setTimeout(() => el.classList.add('is-settled'), 620 + delayMs);
                    }
                });
            });
            productCards.forEach((card) => settleObserver.observe(card, { attributes: true, attributeFilter: ['class'] }));
        }
    }

    /* ── 4. SMOOTH LAZY-IMAGE FADE-IN & VARIANT IMAGE CROSSFADE ── */
    if (!reducedMotion) {
        document.querySelectorAll('img[loading="lazy"]').forEach((img) => {
            if (img.complete && img.naturalWidth > 0) return;
            img.classList.add('vp-img-fade');
            const done = () => img.classList.add('is-loaded');
            img.addEventListener('load', done, { once: true });
            img.addEventListener('error', done, { once: true });
        });

        const variantImg = document.querySelector('[data-variant-image]');
        if (variantImg && 'MutationObserver' in window) {
            const imgObs = new MutationObserver(() => {
                variantImg.classList.add('is-swapping');
                const clear = () => variantImg.classList.remove('is-swapping');
                if (variantImg.complete) {
                    requestAnimationFrame(clear);
                } else {
                    variantImg.addEventListener('load', clear, { once: true });
                    window.setTimeout(clear, 300);
                }
            });
            imgObs.observe(variantImg, { attributes: true, attributeFilter: ['src'] });
        }
    }

    /* ── 5. CART BADGE SPRING BOUNCE ── */
    const badges = document.querySelectorAll('[data-cart-badge], [data-cart-count], .ps-cart-badge, .cart-badge');
    if (badges.length && 'MutationObserver' in window) {
        badges.forEach((badge) => {
            const observer = new MutationObserver(() => {
                badge.classList.remove('is-bouncing');
                void badge.offsetWidth;
                badge.classList.add('is-bouncing');
            });
            observer.observe(badge, { childList: true, characterData: true, subtree: true });
        });
    }
})();
