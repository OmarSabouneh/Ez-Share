// ==========================================================================
// EzShare v3.0 — 16-Theme Handcrafted Palette Engine
// ==========================================================================

(function () {
  const STORAGE_KEY = 'ezshare_theme_v3';
  const DEFAULT_THEME_ID = 'paper-pine';

  const THEMES = [
    // ── DARK THEMES (8) ────────────────────────────────────────────────────
    {
      id: 'obsidian-vermilion',
      name: 'Obsidian & Vermilion',
      mode: 'dark',
      isLight: false,
      vibe: 'Hardware utility — warm charcoal & Braun signal orange',
      bg: '#141413',
      surface: '#1E1E1C',
      surfaceHover: '#272724',
      raised: '#252522',
      border: '#2E2E2B',
      borderStrong: '#3F3F3A',
      text: '#F4F3EE',
      muted: '#9A9891',
      subtle: '#6E6C66',
      primary: '#FF521B',
      primaryHover: '#E84612',
      primaryText: '#FFFFFF',
      primarySoft: 'rgba(255, 82, 27, 0.14)',
      secondary: '#34C77B',
      secondaryText: '#0C1F14',
      secondarySoft: 'rgba(52, 199, 123, 0.14)',
      danger: '#EF4444',
      dangerSoft: 'rgba(239, 68, 68, 0.14)',
      warn: '#F59E0B',
      warnSoft: 'rgba(245, 158, 11, 0.15)',
      track: '#2B2B28'
    },
    {
      id: 'espresso-amber',
      name: 'Espresso & Amber',
      mode: 'dark',
      isLight: false,
      vibe: 'Analog studio — rich warm espresso & amber gold',
      bg: '#161210',
      surface: '#221C19',
      surfaceHover: '#2B2420',
      raised: '#29221E',
      border: '#362C27',
      borderStrong: '#4A3C35',
      text: '#F5EFEA',
      muted: '#A3958B',
      subtle: '#756860',
      primary: '#E59A38',
      primaryHover: '#D48B2B',
      primaryText: '#1A1208',
      primarySoft: 'rgba(229, 154, 56, 0.15)',
      secondary: '#79B886',
      secondaryText: '#0E1F13',
      secondarySoft: 'rgba(121, 184, 134, 0.15)',
      danger: '#E05A5A',
      dangerSoft: 'rgba(224, 90, 90, 0.15)',
      warn: '#E59A38',
      warnSoft: 'rgba(229, 154, 56, 0.16)',
      track: '#312824'
    },
    {
      id: 'moss-matcha',
      name: 'Moss & Matcha',
      mode: 'dark',
      isLight: false,
      vibe: 'Forest graphite — organic dark green & crisp lime',
      bg: '#121714',
      surface: '#1A221D',
      surfaceHover: '#222C26',
      raised: '#202A24',
      border: '#2B3830',
      borderStrong: '#3B4D42',
      text: '#EFF3EE',
      muted: '#8C9B90',
      subtle: '#637368',
      primary: '#B8E986',
      primaryHover: '#A6DB70',
      primaryText: '#101B09',
      primarySoft: 'rgba(184, 233, 134, 0.15)',
      secondary: '#E8C56B',
      secondaryText: '#1F1807',
      secondarySoft: 'rgba(232, 197, 107, 0.15)',
      danger: '#EC6B6B',
      dangerSoft: 'rgba(236, 107, 107, 0.15)',
      warn: '#E8C56B',
      warnSoft: 'rgba(232, 197, 107, 0.16)',
      track: '#27332C'
    },
    {
      id: 'graphite-bone',
      name: 'Graphite & Bone',
      mode: 'dark',
      isLight: false,
      vibe: 'Pure monochrome minimal — neutral black & crisp white',
      bg: '#111111',
      surface: '#1A1A1A',
      surfaceHover: '#232323',
      raised: '#212121',
      border: '#2B2B2B',
      borderStrong: '#3D3D3D',
      text: '#FAFAFA',
      muted: '#8F8F8F',
      subtle: '#666666',
      primary: '#F5F5F5',
      primaryHover: '#E2E2E2',
      primaryText: '#111111',
      primarySoft: 'rgba(245, 245, 245, 0.12)',
      secondary: '#A3E635',
      secondaryText: '#131D06',
      secondarySoft: 'rgba(163, 230, 53, 0.14)',
      danger: '#EF4444',
      dangerSoft: 'rgba(239, 68, 68, 0.14)',
      warn: '#F59E0B',
      warnSoft: 'rgba(245, 158, 11, 0.15)',
      track: '#262626'
    },
    {
      id: 'charcoal-saffron',
      name: 'Charcoal & Saffron',
      mode: 'dark',
      isLight: false,
      vibe: 'Instrument panel — matte charcoal & signal yellow',
      bg: '#171615',
      surface: '#22201E',
      surfaceHover: '#2B2825',
      raised: '#282623',
      border: '#33302D',
      borderStrong: '#47433E',
      text: '#F3F1ED',
      muted: '#99938B',
      subtle: '#706B64',
      primary: '#F2B705',
      primaryHover: '#DFA804',
      primaryText: '#1A1604',
      primarySoft: 'rgba(242, 183, 5, 0.15)',
      secondary: '#5CC8A1',
      secondaryText: '#0A1E17',
      secondarySoft: 'rgba(92, 200, 161, 0.15)',
      danger: '#EF5350',
      dangerSoft: 'rgba(239, 83, 80, 0.15)',
      warn: '#F2B705',
      warnSoft: 'rgba(242, 183, 5, 0.16)',
      track: '#302D29'
    },
    {
      id: 'zinc-copper',
      name: 'Zinc & Copper',
      mode: 'dark',
      isLight: false,
      vibe: 'Machined camera gear — gunmetal & anodized copper',
      bg: '#161617',
      surface: '#202022',
      surfaceHover: '#29292C',
      raised: '#262629',
      border: '#313135',
      borderStrong: '#44444A',
      text: '#F2F2F3',
      muted: '#94949B',
      subtle: '#6A6A71',
      primary: '#D47B4A',
      primaryHover: '#C26C3C',
      primaryText: '#1A0E07',
      primarySoft: 'rgba(212, 123, 74, 0.16)',
      secondary: '#6EBF8B',
      secondaryText: '#0D1F14',
      secondarySoft: 'rgba(110, 191, 139, 0.15)',
      danger: '#E55B5B',
      dangerSoft: 'rgba(229, 91, 91, 0.15)',
      warn: '#E0A44B',
      warnSoft: 'rgba(224, 164, 75, 0.16)',
      track: '#2D2D31'
    },
    {
      id: 'plum-apricot',
      name: 'Plum Noir & Apricot',
      mode: 'dark',
      isLight: false,
      vibe: 'Editorial studio — warm wine-black & muted apricot',
      bg: '#191318',
      surface: '#241C23',
      surfaceHover: '#2E242D',
      raised: '#2B222A',
      border: '#382B36',
      borderStrong: '#4D3C4B',
      text: '#F6EFF4',
      muted: '#A3929E',
      subtle: '#786874',
      primary: '#EB8A68',
      primaryHover: '#DC7A58',
      primaryText: '#21100A',
      primarySoft: 'rgba(235, 138, 104, 0.16)',
      secondary: '#7CC49E',
      secondaryText: '#0D1F16',
      secondarySoft: 'rgba(124, 196, 158, 0.15)',
      danger: '#EC6A76',
      dangerSoft: 'rgba(236, 106, 118, 0.15)',
      warn: '#E8B05C',
      warnSoft: 'rgba(232, 176, 92, 0.16)',
      track: '#332831'
    },
    {
      id: 'cinder-rose',
      name: 'Cinder & Rose',
      mode: 'dark',
      isLight: false,
      vibe: 'Matte cinder neutral & understated dusty rose',
      bg: '#151415',
      surface: '#201E20',
      surfaceHover: '#292629',
      raised: '#262426',
      border: '#332F33',
      borderStrong: '#474147',
      text: '#F5F2F4',
      muted: '#9D959B',
      subtle: '#70696E',
      primary: '#E26D7A',
      primaryHover: '#D15B68',
      primaryText: '#1F0B0E',
      primarySoft: 'rgba(226, 109, 122, 0.16)',
      secondary: '#7DC4A4',
      secondaryText: '#0D1E17',
      secondarySoft: 'rgba(125, 196, 164, 0.15)',
      danger: '#F0636B',
      dangerSoft: 'rgba(240, 99, 107, 0.15)',
      warn: '#E5AE58',
      warnSoft: 'rgba(229, 174, 88, 0.16)',
      track: '#2E2B2E'
    },

    // ── LIGHT THEMES (8) ───────────────────────────────────────────────────
    {
      id: 'paper-pine',
      name: 'Warm Paper & Pine',
      mode: 'light',
      isLight: true,
      vibe: 'Japanese stationery — sunlit off-white & forest green',
      bg: '#F6F4EF',
      surface: '#FFFFFF',
      surfaceHover: '#F0EDE6',
      raised: '#FAF8F4',
      border: '#E2DDD2',
      borderStrong: '#CEC7B8',
      text: '#1C1B18',
      muted: '#6E6A60',
      subtle: '#969186',
      primary: '#1F5E4B',
      primaryHover: '#174A3B',
      primaryText: '#FFFFFF',
      primarySoft: 'rgba(31, 94, 75, 0.10)',
      secondary: '#C96A2B',
      secondaryText: '#FFFFFF',
      secondarySoft: 'rgba(201, 106, 43, 0.12)',
      danger: '#C93636',
      dangerSoft: 'rgba(201, 54, 54, 0.10)',
      warn: '#B4690E',
      warnSoft: 'rgba(180, 105, 14, 0.12)',
      track: '#E6E1D6'
    },
    {
      id: 'swiss-red',
      name: 'Swiss Concrete & Red',
      mode: 'light',
      isLight: true,
      vibe: 'Dieter Rams industrial grid — paper grey & signal red',
      bg: '#ECECE8',
      surface: '#F9F9F6',
      surfaceHover: '#E4E4DE',
      raised: '#F3F3EE',
      border: '#D4D4CD',
      borderStrong: '#BDBDB4',
      text: '#141414',
      muted: '#65655E',
      subtle: '#8E8E86',
      primary: '#D93829',
      primaryHover: '#BE2E20',
      primaryText: '#FFFFFF',
      primarySoft: 'rgba(217, 56, 41, 0.10)',
      secondary: '#181818',
      secondaryText: '#FFFFFF',
      secondarySoft: 'rgba(24, 24, 24, 0.09)',
      danger: '#C62828',
      dangerSoft: 'rgba(198, 40, 40, 0.10)',
      warn: '#B45309',
      warnSoft: 'rgba(180, 83, 9, 0.12)',
      track: '#DADAD3'
    },
    {
      id: 'sandstone-clay',
      name: 'Sandstone & Clay',
      mode: 'light',
      isLight: true,
      vibe: 'Desert editorial — warm beige stone & terracotta clay',
      bg: '#EFEAE2',
      surface: '#FAF7F2',
      surfaceHover: '#E8E0D4',
      raised: '#F4EFE7',
      border: '#DDD5C7',
      borderStrong: '#C8BCAE',
      text: '#241E1A',
      muted: '#786D62',
      subtle: '#9D9185',
      primary: '#C44D2C',
      primaryHover: '#AA3F21',
      primaryText: '#FFFFFF',
      primarySoft: 'rgba(196, 77, 44, 0.11)',
      secondary: '#3F6B4F',
      secondaryText: '#FFFFFF',
      secondarySoft: 'rgba(63, 107, 79, 0.12)',
      danger: '#C43B3B',
      dangerSoft: 'rgba(196, 59, 59, 0.10)',
      warn: '#B56B14',
      warnSoft: 'rgba(181, 107, 20, 0.12)',
      track: '#E1D9CC'
    },
    {
      id: 'porcelain-ochre',
      name: 'Porcelain & Ochre',
      mode: 'light',
      isLight: true,
      vibe: 'Scandinavian minimal — alabaster & muted ochre gold',
      bg: '#F4F3F0',
      surface: '#FFFFFF',
      surfaceHover: '#ECEAE4',
      raised: '#F9F8F6',
      border: '#E4E2DC',
      borderStrong: '#CFCBC2',
      text: '#1B1B19',
      muted: '#706E68',
      subtle: '#9A978F',
      primary: '#B87E14',
      primaryHover: '#9D6A0E',
      primaryText: '#FFFFFF',
      primarySoft: 'rgba(184, 126, 20, 0.12)',
      secondary: '#2F6F5E',
      secondaryText: '#FFFFFF',
      secondarySoft: 'rgba(47, 111, 94, 0.11)',
      danger: '#C93838',
      dangerSoft: 'rgba(201, 56, 56, 0.10)',
      warn: '#B87E14',
      warnSoft: 'rgba(184, 126, 20, 0.13)',
      track: '#E8E6DF'
    },
    {
      id: 'sage-pine',
      name: 'Sage Mist & Pine',
      mode: 'light',
      isLight: true,
      vibe: 'Botanical light mode — muted sage & deep pine',
      bg: '#E9EFEA',
      surface: '#F8FBF8',
      surfaceHover: '#DFEAE1',
      raised: '#F1F6F2',
      border: '#CEDBD0',
      borderStrong: '#B5C8B8',
      text: '#1A2420',
      muted: '#5F7068',
      subtle: '#879990',
      primary: '#2B463C',
      primaryHover: '#1F352D',
      primaryText: '#FFFFFF',
      primarySoft: 'rgba(43, 70, 60, 0.11)',
      secondary: '#B85D3B',
      secondaryText: '#FFFFFF',
      secondarySoft: 'rgba(184, 93, 59, 0.12)',
      danger: '#C53B3B',
      dangerSoft: 'rgba(197, 59, 59, 0.10)',
      warn: '#B4690E',
      warnSoft: 'rgba(180, 105, 14, 0.12)',
      track: '#D5E2D7'
    },
    {
      id: 'linen-espresso',
      name: 'Linen & Espresso',
      mode: 'light',
      isLight: true,
      vibe: 'Warm unbleached linen & rich roasted coffee ink',
      bg: '#F5F0E6',
      surface: '#FCF9F4',
      surfaceHover: '#EDE5D7',
      raised: '#F8F4EC',
      border: '#E2D8C8',
      borderStrong: '#CEC0AA',
      text: '#261C15',
      muted: '#78685B',
      subtle: '#A09082',
      primary: '#5C3D2E',
      primaryHover: '#472E22',
      primaryText: '#FFFFFF',
      primarySoft: 'rgba(92, 61, 46, 0.11)',
      secondary: '#3E7351',
      secondaryText: '#FFFFFF',
      secondarySoft: 'rgba(62, 115, 81, 0.12)',
      danger: '#BF3A3A',
      dangerSoft: 'rgba(191, 58, 58, 0.10)',
      warn: '#B06A12',
      warnSoft: 'rgba(176, 106, 18, 0.12)',
      track: '#E6DCCB'
    },
    {
      id: 'cloud-teal',
      name: 'Cloud & Slate-Teal',
      mode: 'light',
      isLight: true,
      vibe: 'Daylight studio utility — cool cloud & deep teal',
      bg: '#F2F4F3',
      surface: '#FFFFFF',
      surfaceHover: '#E7ECEA',
      raised: '#F7F9F8',
      border: '#DCE2DF',
      borderStrong: '#C4CECA',
      text: '#16201E',
      muted: '#5D6E6A',
      subtle: '#889994',
      primary: '#0F766E',
      primaryHover: '#0C5F59',
      primaryText: '#FFFFFF',
      primarySoft: 'rgba(15, 118, 110, 0.10)',
      secondary: '#C96D12',
      secondaryText: '#FFFFFF',
      secondarySoft: 'rgba(201, 109, 18, 0.11)',
      danger: '#C93838',
      dangerSoft: 'rgba(201, 56, 56, 0.10)',
      warn: '#C96D12',
      warnSoft: 'rgba(201, 109, 18, 0.12)',
      track: '#DFE6E3'
    },
    {
      id: 'alabaster-ink',
      name: 'Alabaster & Ink',
      mode: 'light',
      isLight: true,
      vibe: 'Ultra-clean monochrome light — pure ink & emerald status',
      bg: '#F7F7F5',
      surface: '#FFFFFF',
      surfaceHover: '#EFEFED',
      raised: '#FAFAFA',
      border: '#E5E5E0',
      borderStrong: '#CFCFC8',
      text: '#141414',
      muted: '#666662',
      subtle: '#94948E',
      primary: '#141414',
      primaryHover: '#2B2B2B',
      primaryText: '#FFFFFF',
      primarySoft: 'rgba(20, 20, 20, 0.08)',
      secondary: '#16803C',
      secondaryText: '#FFFFFF',
      secondarySoft: 'rgba(22, 128, 60, 0.11)',
      danger: '#C93636',
      dangerSoft: 'rgba(201, 54, 54, 0.10)',
      warn: '#B4690E',
      warnSoft: 'rgba(180, 105, 14, 0.12)',
      track: '#E6E6E1'
    }
  ];

  function getThemeById(id) {
    return THEMES.find(t => t.id === id) || THEMES.find(t => t.id === DEFAULT_THEME_ID) || THEMES[0];
  }

  function getSavedThemeId() {
    try {
      const saved = localStorage.getItem(STORAGE_KEY);
      if (saved && THEMES.some(t => t.id === saved)) return saved;
    } catch {}
    return DEFAULT_THEME_ID;
  }

  function applyTheme(themeId, syncNative = true) {
    const theme = getThemeById(themeId);
    const root = document.documentElement;

    root.setAttribute('data-theme', theme.id);
    root.setAttribute('data-mode', theme.mode);

    root.style.setProperty('--bg', theme.bg);
    root.style.setProperty('--surface', theme.surface);
    root.style.setProperty('--surface-hover', theme.surfaceHover);
    root.style.setProperty('--raised', theme.raised);
    root.style.setProperty('--border', theme.border);
    root.style.setProperty('--border-strong', theme.borderStrong);
    root.style.setProperty('--text', theme.text);
    root.style.setProperty('--muted', theme.muted);
    root.style.setProperty('--subtle', theme.subtle);
    root.style.setProperty('--primary', theme.primary);
    root.style.setProperty('--primary-hover', theme.primaryHover);
    root.style.setProperty('--primary-text', theme.primaryText);
    root.style.setProperty('--primary-soft', theme.primarySoft);
    root.style.setProperty('--secondary', theme.secondary);
    root.style.setProperty('--secondary-text', theme.secondaryText);
    root.style.setProperty('--secondary-soft', theme.secondarySoft);
    root.style.setProperty('--danger', theme.danger);
    root.style.setProperty('--danger-soft', theme.dangerSoft);
    root.style.setProperty('--warn', theme.warn);
    root.style.setProperty('--warn-soft', theme.warnSoft);
    root.style.setProperty('--track', theme.track);

    try {
      localStorage.setItem(STORAGE_KEY, theme.id);
    } catch {}

    if (syncNative && window.ezshare && typeof window.ezshare.setTheme === 'function') {
      try {
        window.ezshare.setTheme({
          id: theme.id,
          name: theme.name,
          isLight: theme.isLight,
          bg: theme.bg,
          surface: theme.surface,
          surfaceHover: theme.surfaceHover,
          border: theme.border,
          text: theme.text,
          muted: theme.muted,
          primary: theme.primary,
          primaryText: theme.primaryText
        });
      } catch {}
    }

    return theme;
  }

  window.EzShareThemes = {
    list: THEMES,
    defaultId: DEFAULT_THEME_ID,
    getById: getThemeById,
    getSavedId: getSavedThemeId,
    apply: applyTheme
  };

  // Apply immediately before first paint to prevent flash of unstyled theme
  applyTheme(getSavedThemeId(), false);
})();
