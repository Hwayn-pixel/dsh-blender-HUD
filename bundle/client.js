window.__ModuleLoader__.load({
  id: '@local/blender-mode',
  factory(require) {
    const React = require('react');
    const h = React.createElement;

    const SETTINGS_DEFAULTS = {
      transitionDuration: 1600,
      autoStartBlender: true,
      transitionSound: false,
      transitionEnabled: true,
    };

    function CubeIcon() {
      return h('svg', {
        width: 12,
        height: 12,
        viewBox: '0 0 24 24',
        fill: 'none',
        stroke: 'currentColor',
        strokeWidth: 1.8,
        strokeLinejoin: 'round',
        'aria-hidden': true,
      },
      h('path', { d: 'M12 2l9 5v10l-9 5-9-5V7z' }),
      h('path', { d: 'M3 7l9 5 9-5' }),
      h('path', { d: 'M12 12v10' }));
    }

    function showCurtain() {
      const existing = document.getElementById('blender-mode-curtain');
      if (existing) existing.remove();
      const curtain = document.createElement('div');
      curtain.id = 'blender-mode-curtain';
      Object.assign(curtain.style, {
        position: 'fixed',
        inset: '0',
        zIndex: '2147483647',
        display: 'grid',
        placeItems: 'center',
        background: 'radial-gradient(120% 90% at 50% 20%, #1e2028 0%, #121318 55%, #0b0c10 100%)',
        color: 'rgba(236,236,241,.72)',
        font: '13px "Segoe UI Variable Text", "Segoe UI", "Microsoft YaHei UI", sans-serif',
        letterSpacing: '.04em',
        opacity: '0',
        transition: 'opacity .18s ease',
        pointerEvents: 'all',
      });
      curtain.textContent = '正在进入 Blender 模式…';
      document.body.appendChild(curtain);
      requestAnimationFrame(() => { curtain.style.opacity = '1'; });
      return curtain;
    }

    function hideCurtain(curtain, delay) {
      if (!curtain) return;
      setTimeout(() => {
        curtain.style.opacity = '0';
        setTimeout(() => curtain.remove(), 220);
      }, delay || 0);
    }

    async function postJson(url, body) {
      const response = await fetch(url, {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify(body || {}),
      });
      if (!response.ok) throw new Error(url + ': ' + response.status);
      return response;
    }

    function BlenderModeButton(props) {
      const [busy, setBusy] = React.useState(false);
      const [failed, setFailed] = React.useState(false);

      const open = React.useCallback(async () => {
        if (busy) return;
        setBusy(true);
        setFailed(false);
        const curtain = showCurtain();
        try {
          const sessionId = props && typeof props.sessionId === 'string' ? props.sessionId : null;
          try {
            await postJson('/blender-mode/transition/start', { sessionId });
            hideCurtain(curtain, 6000);
          } catch (error) {
            await postJson('/blender-mode/hud/open', { sessionId });
            hideCurtain(curtain, 2200);
          }
        } catch {
          setFailed(true);
          hideCurtain(curtain, 0);
        } finally {
          setBusy(false);
        }
      }, [busy, props && props.sessionId]);

      const style = {
        display: 'inline-flex',
        alignItems: 'center',
        gap: 5,
        height: 26,
        padding: '0 9px',
        borderRadius: 999,
        border: '1px solid var(--dsw-alias-border-l1)',
        background: 'transparent',
        color: failed
          ? 'var(--dsw-alias-state-error-primary)'
          : 'var(--dsw-alias-label-secondary)',
        fontSize: 12,
        fontFamily: 'inherit',
        lineHeight: 1,
        cursor: busy ? 'progress' : 'pointer',
        opacity: busy ? 0.65 : 1,
      };

      return h('button', {
        type: 'button',
        title: '进入 Blender 模式',
        'aria-label': '进入 Blender 模式',
        'aria-busy': busy,
        style,
        onClick: open,
      }, h(CubeIcon), 'Blender');
    }

    function BlenderSettings() {
      const [processInfo, setProcessInfo] = React.useState(null);
      const [bridgeInfo, setBridgeInfo] = React.useState(null);
      const [busy, setBusy] = React.useState(false);
      const [settings, setSettings] = React.useState(SETTINGS_DEFAULTS);
      const [note, setNote] = React.useState('');

      const refresh = React.useCallback(async () => {
        setBusy(true);
        try {
          const [processResponse, bridgeResponse] = await Promise.all([
            fetch('/blender-mode/hud/process').then((response) => response.json()),
            fetch('/blender-mode/hud/blender').then((response) => response.json()),
          ]);
          setProcessInfo(processResponse);
          setBridgeInfo(bridgeResponse);
        } catch {
          setProcessInfo({ running: false, pids: [] });
          setBridgeInfo({ connected: false });
        } finally {
          setBusy(false);
        }
      }, []);

      React.useEffect(() => {
        refresh();
        fetch('/blender-mode/settings')
          .then((response) => response.json())
          .then((value) => setSettings({ ...SETTINGS_DEFAULTS, ...(value || {}) }))
          .catch(() => {});
        const timer = setInterval(refresh, 5000);
        return () => clearInterval(timer);
      }, [refresh]);

      const update = (patch) => {
        setSettings((current) => ({ ...current, ...patch }));
        setNote('');
      };

      const save = React.useCallback(async () => {
        setNote('保存中…');
        try {
          const response = await postJson('/blender-mode/settings', settings);
          const value = await response.json();
          setSettings({ ...SETTINGS_DEFAULTS, ...(value || {}) });
          setNote('已保存');
        } catch {
          setNote('保存失败');
        }
      }, [settings]);

      const preview = React.useCallback(async () => {
        setNote('预览中…');
        try {
          await postJson('/blender-mode/transition/start', {
            duration: settings.transitionDuration,
          });
          setNote('已启动');
        } catch {
          setNote('预览失败');
        }
      }, [settings.transitionDuration]);

      const openHud = React.useCallback(async () => {
        try {
          await postJson('/blender-mode/hud/open', {});
        } catch {
          // The HUD surfaces its own failures.
        }
      }, []);

      const running = Boolean(processInfo && processInfo.running);
      const connected = Boolean(bridgeInfo && bridgeInfo.connected);
      const pids = processInfo && Array.isArray(processInfo.pids) ? processInfo.pids : [];
      const version = bridgeInfo && typeof bridgeInfo.version === 'string' ? bridgeInfo.version : '';

      const rowStyle = {
        display: 'flex',
        alignItems: 'center',
        justifyContent: 'space-between',
        gap: 12,
        fontSize: 13,
      };
      const dotStyle = (ok) => ({
        width: 8,
        height: 8,
        borderRadius: 4,
        display: 'inline-block',
        marginRight: 8,
        background: ok
          ? 'var(--dsw-alias-state-success-primary)'
          : 'var(--dsw-alias-state-idle-primary)',
      });
      const statusRow = (label, value, ok) => h('div', { style: rowStyle },
        h('span', { style: { color: 'var(--dsw-alias-label-secondary)' } }, label),
        h('span', {
          style: {
            display: 'inline-flex',
            alignItems: 'center',
            color: 'var(--dsw-alias-label-primary)',
          },
        }, h('span', { style: dotStyle(ok) }), value));

      const buttonStyle = {
        height: 30,
        padding: '0 14px',
        borderRadius: 8,
        border: '1px solid var(--dsw-alias-border-l1)',
        background: 'var(--dsw-alias-bg-layer-2)',
        color: 'var(--dsw-alias-label-primary)',
        fontSize: 12,
        cursor: 'pointer',
      };

      const cardStyle = {
        border: '1px solid var(--dsw-alias-border-l1)',
        background: 'var(--dsw-alias-bg-layer-1)',
        borderRadius: 12,
        padding: 16,
        display: 'grid',
        gap: 12,
      };

      const labelStyle = {
        fontSize: 13,
        color: 'var(--dsw-alias-label-primary)',
      };
      const hintStyle = {
        fontSize: 11,
        color: 'var(--dsw-alias-label-secondary)',
        marginTop: 2,
      };
      const controlStyle = {
        height: 28,
        borderRadius: 8,
        border: '1px solid var(--dsw-alias-border-l1)',
        background: 'var(--dsw-alias-bg-layer-2)',
        color: 'var(--dsw-alias-label-primary)',
        fontSize: 12,
        padding: '0 8px',
      };

      const durations = [
        [1900, '轻柔 · 1.9s'],
        [1600, '标准 · 1.6s'],
        [1250, '利落 · 1.25s'],
      ];
      const isPreset = durations.some(([value]) => value === settings.transitionDuration);

      const durationRow = h('div', { style: rowStyle },
        h('div', null,
          h('div', { style: labelStyle }, '转场时长'),
          h('div', { style: hintStyle }, '从 DSH 变到 Blender 的动画长度')),
        h('div', { style: { display: 'flex', gap: 8, alignItems: 'center' } },
          h('select', {
            style: controlStyle,
            value: isPreset ? String(settings.transitionDuration) : 'custom',
            onChange: (event) => {
              const value = event.target.value;
              if (value === 'custom') update({ transitionDuration: 1600 });
              else update({ transitionDuration: Number(value) });
            },
          },
          durations.map(([value, label]) => h('option', { key: value, value }, label)),
          h('option', { value: 'custom' }, '自定义')),
          h('input', {
            type: 'range',
            min: 700,
            max: 2400,
            step: 50,
            value: settings.transitionDuration,
            style: { width: 110 },
            onChange: (event) => update({ transitionDuration: Number(event.target.value) }),
          }),
          h('span', {
            style: { fontSize: 12, color: 'var(--dsw-alias-label-secondary)', width: 46 },
          }, settings.transitionDuration + 'ms')));

      const toggleRow = (label, hint, key) => h('div', { style: rowStyle },
        h('div', null,
          h('div', { style: labelStyle }, label),
          h('div', { style: hintStyle }, hint)),
        h('input', {
          type: 'checkbox',
          checked: Boolean(settings[key]),
          style: { width: 16, height: 16, accentColor: 'var(--dsw-alias-brand-primary)' },
          onChange: (event) => update({ [key]: event.target.checked }),
        }));

      return h('div', { style: { display: 'grid', gap: 14 } },
        h('p', {
          style: {
            margin: 0,
            fontSize: 13,
            color: 'var(--dsw-alias-label-secondary)',
          },
        }, '检测本机的 Blender 进程，以及进入 Blender 模式时的转场效果。'),
        h('div', { style: cardStyle },
          statusRow(
            'Blender 进程',
            running
              ? '运行中' + (pids.length > 0 ? ' · PID ' + pids.join(', ') : '')
              : '未运行',
            running,
          ),
          statusRow(
            'Blender Mode Bridge',
            connected ? '已连接' + (version ? ' · ' + version : '') : '未连接',
            connected,
          ),
          h('div', { style: { display: 'flex', gap: 10 } },
            h('button', {
              type: 'button',
              onClick: refresh,
              disabled: busy,
              style: buttonStyle,
            }, busy ? '检测中…' : '重新检测'),
            h('button', {
              type: 'button',
              onClick: openHud,
              style: buttonStyle,
            }, '打开 HUD'))),

        h('div', { style: cardStyle },
          h('div', {
            style: { fontSize: 11, letterSpacing: '0.08em', color: 'var(--dsw-alias-label-secondary)' },
          }, '转场'),
          durationRow,
          toggleRow('启用转场', '关闭后点击 Blender 直接打开 HUD，不播动画', 'transitionEnabled'),
          toggleRow('自动启动 Blender', 'Blender 没开时自动拉起，再完成合体', 'autoStartBlender'),
          toggleRow('转场音效', '很轻的一声“咔哒 + 气流”', 'transitionSound'),
          h('div', { style: { display: 'flex', gap: 10, alignItems: 'center', marginTop: 2 } },
            h('button', { type: 'button', onClick: save, style: buttonStyle }, '保存设置'),
            h('button', { type: 'button', onClick: preview, style: buttonStyle }, '预览转场'),
            h('span', {
              style: { fontSize: 11, color: 'var(--dsw-alias-label-secondary)' },
            }, note))),

        !running ? h('p', {
          style: {
            margin: 0,
            fontSize: 12,
            color: 'var(--dsw-alias-label-secondary)',
          },
        }, '未检测到 Blender 进程：转场中会自动启动（可在上方关闭）。') : null,
        running && !connected ? h('p', {
          style: {
            margin: 0,
            fontSize: 12,
            color: 'var(--dsw-alias-state-warn-primary)',
          },
        }, 'Blender 已启动，但桥未连接：请在 Blender 偏好设置 > 插件中启用 Blender Mode Bridge。') : null);
    }

    return {
      inject: ['slots'],
      apply(ctx) {
        ctx.slots.inject('conversation.input.left', () => ctx.slots.register({
          name: 'conversation.input.left',
          id: 'blender-mode.entry',
          order: 20,
        }, BlenderModeButton));
        ctx.slots.inject('settings.section', () => ctx.slots.register({
          name: 'settings.section',
          id: 'blender-mode',
          order: 30,
          label: 'Blender 模式',
        }, BlenderSettings));
      },
    };
  },
});
