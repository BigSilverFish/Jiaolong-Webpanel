import type { DeviceControlState, RgbColor } from '../types';

interface ControlDeckProps {
  state: DeviceControlState;
  writeUnlocked: boolean;
  busy: boolean;
  onUnlockRequest: () => void;
  onPerformanceMode: (mode: 'quiet' | 'balance' | 'performance') => void;
  onMaxFan: (enabled: boolean) => void;
  onLogoLight: (enabled: boolean) => void;
  onKeyboard: (payload: {
    mode?: 'off' | 'cyclic' | 'fixed';
    brightness?: number;
    color?: RgbColor;
  }) => void;
  onLocks: (payload: { fnLock?: boolean; tpLock?: boolean }) => void;
  onRequestGpuMode: (mode: 'hybrid' | 'discrete') => void;
}

const PRESET_COLORS: { name: string; rgb: RgbColor; hex: string }[] = [
  { name: '冰川青', rgb: { r: 0, g: 229, b: 255 }, hex: '#00e5ff' },
  { name: '蛟龙蓝', rgb: { r: 37, g: 99, b: 235 }, hex: '#2563eb' },
  { name: '赛博紫', rgb: { r: 168, g: 85, b: 247 }, hex: '#a855f7' },
  { name: '烈焰红', rgb: { r: 239, g: 68, b: 68 }, hex: '#ef4444' },
  { name: '极光绿', rgb: { r: 34, g: 197, b: 94 }, hex: '#22c55e' },
  { name: '纯白光', rgb: { r: 255, g: 255, b: 255 }, hex: '#ffffff' }
];

function rgbToHex({ r, g, b }: RgbColor): string {
  const toHex = (n: number) => Math.max(0, Math.min(255, n)).toString(16).padStart(2, '0');
  return `#${toHex(r)}${toHex(g)}${toHex(b)}`;
}

function hexToRgb(hex: string): RgbColor {
  const clean = hex.replace('#', '');
  const n = parseInt(clean, 16);
  return {
    r: (n >> 16) & 255,
    g: (n >> 8) & 255,
    b: n & 255
  };
}

export function ControlDeck({
  state,
  writeUnlocked,
  busy,
  onUnlockRequest,
  onPerformanceMode,
  onMaxFan,
  onLogoLight,
  onKeyboard,
  onLocks,
  onRequestGpuMode
}: ControlDeckProps) {
  const disabled = !writeUnlocked || busy;

  return (
    <div className="tab-card-stack">
      {!writeUnlocked && (
        <div className="lock-banner">
          <div>
            <strong>只读监看模式</strong>
            <p>为防止平板误触硬件，写入控制默认锁定。</p>
          </div>
          <button type="button" className="btn-primary" onClick={onUnlockRequest}>
            输入 PIN 解锁
          </button>
        </div>
      )}

      {state.pendingRebootForGpuMode && (
        <div className="reboot-banner" role="status">
          显卡输出模式切换指令已写入 WMI，请保存电脑工作后手动重启生效。
        </div>
      )}

      <div className="panel-card">
        <div className="section-title-row">
          <h3>性能模式</h3>
          <span className="badge-subtle">WMI · SystemPerMode</span>
        </div>
        <div className="seg-group three-col">
          <button
            type="button"
            disabled={disabled}
            className={`touch-btn ${state.performanceMode === 'quiet' ? 'is-active is-quiet' : ''}`}
            onClick={() => onPerformanceMode('quiet')}
          >
            <span className="btn-main">办公安静</span>
            <span className="btn-sub">Quiet</span>
          </button>
          <button
            type="button"
            disabled={disabled}
            className={`touch-btn ${state.performanceMode === 'balance' ? 'is-active is-balance' : ''}`}
            onClick={() => onPerformanceMode('balance')}
          >
            <span className="btn-main">平衡模式</span>
            <span className="btn-sub">Balance</span>
          </button>
          <button
            type="button"
            disabled={disabled}
            className={`touch-btn ${state.performanceMode === 'performance' ? 'is-active is-perf' : ''}`}
            onClick={() => onPerformanceMode('performance')}
          >
            <span className="btn-main">狂飙游戏</span>
            <span className="btn-sub">Performance</span>
          </button>
        </div>
      </div>

      <div className="panel-card">
        <div className="section-title-row">
          <h3>散热与外设快捷开关</h3>
          <span className="badge-subtle">大触控防误触</span>
        </div>
        <div className="toggle-grid">
          <button
            type="button"
            disabled={disabled}
            className={`touch-btn toggle-tile ${state.maxFan ? 'is-active is-danger' : ''}`}
            onClick={() => onMaxFan(!state.maxFan)}
          >
            <span className="btn-main">一键强冷</span>
            <span className="btn-sub">{state.maxFan ? '全速开启' : '自动温控'}</span>
          </button>
          <button
            type="button"
            disabled={disabled}
            className={`touch-btn toggle-tile ${state.logoLight ? 'is-active' : ''}`}
            onClick={() => onLogoLight(!state.logoLight)}
          >
            <span className="btn-main">Logo 氛围灯</span>
            <span className="btn-sub">{state.logoLight ? '已开启' : '已关闭'}</span>
          </button>
          <button
            type="button"
            disabled={disabled}
            className={`touch-btn toggle-tile ${state.fnLock ? 'is-active' : ''}`}
            onClick={() => onLocks({ fnLock: !state.fnLock })}
          >
            <span className="btn-main">Fn 功能锁</span>
            <span className="btn-sub">{state.fnLock ? '已锁定' : '未锁定'}</span>
          </button>
          <button
            type="button"
            disabled={disabled}
            className={`touch-btn toggle-tile ${state.tpLock ? 'is-active' : ''}`}
            onClick={() => onLocks({ tpLock: !state.tpLock })}
          >
            <span className="btn-main">触控板锁</span>
            <span className="btn-sub">{state.tpLock ? '已禁用' : '已启用'}</span>
          </button>
        </div>
      </div>

      <div className="panel-card">
        <div className="section-title-row">
          <h3>RGB 键盘灯效</h3>
          <span className="badge-subtle">亮度 {state.keyboardBrightness} / 4</span>
        </div>
        <div className="seg-group three-col">
          <button
            type="button"
            disabled={disabled}
            className={`touch-btn ${state.keyboardMode === 'off' ? 'is-active' : ''}`}
            onClick={() => onKeyboard({ mode: 'off' })}
          >
            <span className="btn-main">关闭背光</span>
          </button>
          <button
            type="button"
            disabled={disabled}
            className={`touch-btn ${state.keyboardMode === 'cyclic' ? 'is-active' : ''}`}
            onClick={() => onKeyboard({ mode: 'cyclic' })}
          >
            <span className="btn-main">RGB 循环</span>
          </button>
          <button
            type="button"
            disabled={disabled}
            className={`touch-btn ${state.keyboardMode === 'fixed' ? 'is-active' : ''}`}
            onClick={() => onKeyboard({ mode: 'fixed' })}
          >
            <span className="btn-main">单色常亮</span>
          </button>
        </div>

        <div className="slider-row">
          <label htmlFor="kb-brightness">键盘亮度</label>
          <input
            id="kb-brightness"
            type="range"
            min={0}
            max={4}
            step={1}
            disabled={disabled}
            value={state.keyboardBrightness}
            onChange={(e) => onKeyboard({ brightness: Number(e.target.value) })}
          />
          <span className="slider-val">{state.keyboardBrightness}</span>
        </div>

        <div className="color-row">
          <div className="swatch-list" role="group" aria-label="快捷灯效颜色">
            {PRESET_COLORS.map((preset) => (
              <button
                key={preset.name}
                type="button"
                disabled={disabled}
                className="color-swatch"
                style={{ backgroundColor: preset.hex }}
                title={preset.name}
                aria-label={`设为${preset.name}`}
                onClick={() => onKeyboard({ mode: 'fixed', color: preset.rgb })}
              />
            ))}
          </div>
          <label className="color-picker-wrap">
            <span>自定义</span>
            <input
              type="color"
              disabled={disabled}
              value={rgbToHex(state.keyboardColor)}
              onChange={(e) => onKeyboard({ mode: 'fixed', color: hexToRgb(e.target.value) })}
              aria-label="自定义 RGB 键盘颜色"
            />
          </label>
        </div>
      </div>

      <div className="panel-card">
        <div className="section-title-row">
          <h3>显卡输出模式</h3>
          <span className="badge-warn">需重启生效</span>
        </div>
        <div className="seg-group two-col">
          <button
            type="button"
            disabled={disabled}
            className={`touch-btn ${state.gpuMode === 'hybrid' ? 'is-active' : ''}`}
            onClick={() => onRequestGpuMode('hybrid')}
          >
            <span className="btn-main">混合输出</span>
            <span className="btn-sub">Hybrid · 续航优先</span>
          </button>
          <button
            type="button"
            disabled={disabled}
            className={`touch-btn ${state.gpuMode === 'discrete' ? 'is-active is-perf' : ''}`}
            onClick={() => onRequestGpuMode('discrete')}
          >
            <span className="btn-main">独显直连</span>
            <span className="btn-sub">Discrete · 性能优先</span>
          </button>
        </div>
      </div>
    </div>
  );
}
