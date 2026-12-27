import { useEffect, useRef, useState } from 'react';
import type { FanCurveConfig, FanCurvePoint, FanCurveRuntimeStatus } from '../types';

interface FanCurveEditorProps {
  runtime: FanCurveRuntimeStatus;
  writeUnlocked: boolean;
  busy: boolean;
  onUnlockRequest: () => void;
  onSaveCurve: (config: FanCurveConfig) => void;
  onImportAppInfo: () => void;
}

const MIN_TEMP = 35;
const MAX_TEMP = 98;
const MIN_RPM = 2200;
const MAX_RPM = 5800;

const SVG_W = 560;
const SVG_H = 260;
const PAD_L = 48;
const PAD_R = 18;
const PAD_T = 18;
const PAD_B = 34;

const CURVE_PRESETS: { name: string; points: FanCurvePoint[] }[] = [
  {
    name: '安静办公',
    points: [
      { tempC: 40, rpm: 2200 },
      { tempC: 52, rpm: 2300 },
      { tempC: 64, rpm: 2600 },
      { tempC: 74, rpm: 3000 },
      { tempC: 82, rpm: 3600 },
      { tempC: 88, rpm: 4400 },
      { tempC: 94, rpm: 5500 }
    ]
  },
  {
    name: '均衡游戏',
    points: [
      { tempC: 40, rpm: 2200 },
      { tempC: 50, rpm: 2600 },
      { tempC: 60, rpm: 3100 },
      { tempC: 70, rpm: 3700 },
      { tempC: 78, rpm: 4400 },
      { tempC: 85, rpm: 5100 },
      { tempC: 92, rpm: 5800 }
    ]
  },
  {
    name: '激进散热',
    points: [
      { tempC: 40, rpm: 2700 },
      { tempC: 50, rpm: 3300 },
      { tempC: 60, rpm: 3900 },
      { tempC: 70, rpm: 4600 },
      { tempC: 78, rpm: 5200 },
      { tempC: 84, rpm: 5600 },
      { tempC: 90, rpm: 5800 }
    ]
  }
];

function tempToX(temp: number): number {
  const ratio = (temp - MIN_TEMP) / (MAX_TEMP - MIN_TEMP);
  return PAD_L + Math.max(0, Math.min(1, ratio)) * (SVG_W - PAD_L - PAD_R);
}

function rpmToY(rpm: number): number {
  const ratio = (rpm - MIN_RPM) / (MAX_RPM - MIN_RPM);
  return SVG_H - PAD_B - Math.max(0, Math.min(1, ratio)) * (SVG_H - PAD_T - PAD_B);
}

function xToTemp(x: number): number {
  const ratio = (x - PAD_L) / (SVG_W - PAD_L - PAD_R);
  return Math.round(MIN_TEMP + Math.max(0, Math.min(1, ratio)) * (MAX_TEMP - MIN_TEMP));
}

function yToRpm(y: number): number {
  const ratio = (SVG_H - PAD_B - y) / (SVG_H - PAD_T - PAD_B);
  const raw = MIN_RPM + Math.max(0, Math.min(1, ratio)) * (MAX_RPM - MIN_RPM);
  return Math.max(MIN_RPM, Math.min(MAX_RPM, Math.round(raw / 100) * 100));
}

export function FanCurveEditor({
  runtime,
  writeUnlocked,
  busy,
  onUnlockRequest,
  onSaveCurve,
  onImportAppInfo
}: FanCurveEditorProps) {
  const [draft, setDraft] = useState<FanCurveConfig>(runtime.config);
  const [dirty, setDirty] = useState(false);
  const [activeIdx, setActiveIdx] = useState<number | null>(null);
  const svgRef = useRef<SVGSVGElement>(null);

  useEffect(() => {
    if (!dirty && activeIdx === null) {
      setDraft(runtime.config);
    }
  }, [runtime.config, dirty, activeIdx]);

  const disabled = !writeUnlocked || busy;

  const updatePointFromPointer = (clientX: number, clientY: number, index: number) => {
    const svg = svgRef.current;
    if (!svg) return;
    const rect = svg.getBoundingClientRect();
    const sx = ((clientX - rect.left) / rect.width) * SVG_W;
    const sy = ((clientY - rect.top) / rect.height) * SVG_H;

    setDraft((prev) => {
      const nextPoints = prev.points.map((p) => ({ ...p }));
      const minT = index === 0 ? MIN_TEMP : nextPoints[index - 1].tempC + 2;
      const maxT = index === nextPoints.length - 1 ? MAX_TEMP : nextPoints[index + 1].tempC - 2;
      const clampedT = Math.max(minT, Math.min(maxT, xToTemp(sx)));
      const clampedRpm = yToRpm(sy);
      nextPoints[index] = { tempC: clampedT, rpm: clampedRpm };
      return { ...prev, points: nextPoints };
    });
    setDirty(true);
  };

  const handlePointerMove = (e: React.PointerEvent<SVGSVGElement>) => {
    if (activeIdx === null || disabled) return;
    updatePointFromPointer(e.clientX, e.clientY, activeIdx);
  };

  const handlePointerUp = () => {
    setActiveIdx(null);
  };

  const polyline = draft.points.map((p) => `${tempToX(p.tempC).toFixed(1)},${rpmToY(p.rpm).toFixed(1)}`).join(' ');
  const activeTempX = tempToX(runtime.activeTempC || 45);

  return (
    <div className="tab-card-stack">
      {!writeUnlocked && (
        <div className="lock-banner">
          <div>
            <strong>只读预览风扇曲线</strong>
            <p>解锁后可拖拽 7 个温控点并交给 PC 端后台托管。</p>
          </div>
          <button type="button" className="btn-primary" onClick={onUnlockRequest}>
            解锁控制
          </button>
        </div>
      )}

      <div className="panel-card">
        <div className="section-title-row">
          <div>
            <h3>7 点智能温控曲线</h3>
            <p className="muted-copy">
              当前监测温度 <strong>{runtime.activeTempC.toFixed(1)}°C</strong> ·{' '}
              {runtime.config.enabled ? (
                <>
                  目标转速 <strong>{runtime.targetRpm} RPM</strong>
                  {runtime.watchdogTriggered && <span className="badge-danger"> 看门狗全速兜底</span>}
                </>
              ) : (
                '系统默认温控中（曲线未启用）'
              )}
            </p>
          </div>
          <button
            type="button"
            disabled={disabled}
            className={`btn-primary ${draft.enabled ? 'btn-active-danger' : ''}`}
            onClick={() => {
              const next = { ...draft, enabled: !draft.enabled };
              setDraft(next);
              setDirty(false);
              onSaveCurve(next);
            }}
          >
            {draft.enabled ? '停用托管曲线' : '启用并应用曲线'}
          </button>
        </div>

        <div className="curve-canvas-wrap">
          <svg
            ref={svgRef}
            className="curve-svg"
            viewBox={`0 0 ${SVG_W} ${SVG_H}`}
            onPointerMove={handlePointerMove}
            onPointerUp={handlePointerUp}
            onPointerCancel={handlePointerUp}
            role="img"
            aria-label="7 点温度与风扇转速曲线画布"
          >
            {[2200, 3000, 4000, 5000, 5800].map((rpm) => {
              const y = rpmToY(rpm);
              return (
                <g key={rpm}>
                  <line x1={PAD_L} y1={y} x2={SVG_W - PAD_R} y2={y} className="curve-grid" />
                  <text x={PAD_L - 6} y={y + 4} textAnchor="end" className="curve-axis-text">
                    {(rpm / 1000).toFixed(1)}k
                  </text>
                </g>
              );
            })}

            {[40, 50, 60, 70, 80, 90].map((t) => {
              const x = tempToX(t);
              return (
                <g key={t}>
                  <line x1={x} y1={PAD_T} x2={x} y2={SVG_H - PAD_B} className="curve-grid" />
                  <text x={x} y={SVG_H - 12} textAnchor="middle" className="curve-axis-text">
                    {t}°C
                  </text>
                </g>
              );
            })}

            <line
              x1={activeTempX}
              y1={PAD_T}
              x2={activeTempX}
              y2={SVG_H - PAD_B}
              className="curve-live-line"
            />

            <polyline points={polyline} fill="none" stroke="#00e5ff" strokeWidth="3" strokeLinecap="round" strokeLinejoin="round" />

            {draft.points.map((pt, idx) => {
              const cx = tempToX(pt.tempC);
              const cy = rpmToY(pt.rpm);
              const isSelected = activeIdx === idx;
              return (
                <g
                  key={idx}
                  className="curve-node-group"
                  onPointerDown={(e) => {
                    if (disabled) return;
                    e.currentTarget.setPointerCapture(e.pointerId);
                    setActiveIdx(idx);
                    updatePointFromPointer(e.clientX, e.clientY, idx);
                  }}
                >
                  <circle cx={cx} cy={cy} r={20} fill="transparent" />
                  <circle
                    cx={cx}
                    cy={cy}
                    r={isSelected ? 9 : 7}
                    fill={isSelected ? '#ffffff' : '#00e5ff'}
                    stroke="#090d16"
                    strokeWidth="2.5"
                  />
                  <text x={cx} y={cy - 12} textAnchor="middle" className="curve-node-label">
                    {pt.tempC}°/{pt.rpm}
                  </text>
                </g>
              );
            })}
          </svg>
        </div>

        <div className="curve-controls-row">
          <div className="control-inline-group">
            <label htmlFor="curve-sensor">温控源</label>
            <select
              id="curve-sensor"
              disabled={disabled}
              value={draft.sensorSource}
              onChange={(e) => {
                setDraft({ ...draft, sensorSource: e.target.value as 'max' | 'cpu' | 'gpu' });
                setDirty(true);
              }}
            >
              <option value="max">CPU / GPU 取最高温</option>
              <option value="cpu">仅跟随 CPU</option>
              <option value="gpu">仅跟随 GPU</option>
            </select>
          </div>

          <div className="control-inline-group">
            <label htmlFor="curve-hyst">迟滞防抖</label>
            <select
              id="curve-hyst"
              disabled={disabled}
              value={draft.hysteresisC}
              onChange={(e) => {
                setDraft({ ...draft, hysteresisC: Number(e.target.value) });
                setDirty(true);
              }}
            >
              {[1, 2, 3, 4, 5].map((h) => (
                <option key={h} value={h}>{h}°C</option>
              ))}
            </select>
          </div>

          <div className="control-inline-group">
            <label htmlFor="curve-emerg">看门狗全速</label>
            <select
              id="curve-emerg"
              disabled={disabled}
              value={draft.emergencyTempC}
              onChange={(e) => {
                setDraft({ ...draft, emergencyTempC: Number(e.target.value) });
                setDirty(true);
              }}
            >
              {[90, 93, 95, 97, 100].map((t) => (
                <option key={t} value={t}>≥ {t}°C</option>
              ))}
            </select>
          </div>
        </div>

        <div className="curve-actions-row">
          <div className="preset-pills">
            {CURVE_PRESETS.map((preset) => (
              <button
                key={preset.name}
                type="button"
                disabled={disabled}
                className="btn-mini"
                onClick={() => {
                  setDraft({ ...draft, points: preset.points });
                  setDirty(true);
                }}
              >
                {preset.name}
              </button>
            ))}
            <button type="button" disabled={disabled} className="btn-mini" onClick={onImportAppInfo}>
              导入原软件档位
            </button>
          </div>

          <button
            type="button"
            disabled={disabled || !dirty}
            className="btn-primary"
            onClick={() => {
              setDirty(false);
              onSaveCurve(draft);
            }}
          >
            {dirty ? '保存并下发曲线' : '曲线已同步'}
          </button>
        </div>
      </div>
    </div>
  );
}
