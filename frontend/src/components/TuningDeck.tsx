import { useEffect, useState } from 'react';
import type { CpuTuningState, TuningState } from '../types';

interface TuningDeckProps {
  tuning: TuningState;
  writeUnlocked: boolean;
  busy: boolean;
  onUnlockRequest: () => void;
  onApplyCpu: (payload: Partial<CpuTuningState>) => void;
  onApplyGpu: (payload: { coreOffsetMhz?: number; memoryOffsetMhz?: number; maxClockMhz?: number }) => void;
  onRequestDangerousGpuPower: () => void;
  onRequestResetDefaults: () => void;
}

export function TuningDeck({
  tuning,
  writeUnlocked,
  busy,
  onUnlockRequest,
  onApplyCpu,
  onApplyGpu,
  onRequestDangerousGpuPower,
  onRequestResetDefaults
}: TuningDeckProps) {
  const [cpuDraft, setCpuDraft] = useState(tuning.cpu);
  const [coreOffset, setCoreOffset] = useState(tuning.gpu.coreOffsetMhz);
  const [memOffset, setMemOffset] = useState(tuning.gpu.memoryOffsetMhz);
  const [gpuLockMhz, setGpuLockMhz] = useState(tuning.gpu.maxClockMhz);

  useEffect(() => {
    setCpuDraft(tuning.cpu);
    setCoreOffset(tuning.gpu.coreOffsetMhz);
    setMemOffset(tuning.gpu.memoryOffsetMhz);
    setGpuLockMhz(tuning.gpu.maxClockMhz);
  }, [tuning]);

  const disabled = !writeUnlocked || busy;

  return (
    <div className="tab-card-stack">
      {!writeUnlocked && (
        <div className="lock-banner">
          <div>
            <strong>超频调校已锁定</strong>
            <p>所有功耗墙、降压与显卡超频均受服务端硬性安全范围校验保护。</p>
          </div>
          <button type="button" className="btn-primary" onClick={onUnlockRequest}>
            解锁控制
          </button>
        </div>
      )}

      <div className="panel-card">
        <div className="section-title-row">
          <div>
            <h3>安全总控与状态</h3>
            <p className="muted-copy">
              NvAPI: {tuning.nvApiAvailable ? '就绪' : '未检测到'} · Ryzen SMU: {tuning.smuAvailable ? '就绪' : '按需加载'}
            </p>
          </div>
          <button type="button" disabled={disabled} className="btn-danger" onClick={onRequestResetDefaults}>
            一键恢复安全默认
          </button>
        </div>
      </div>

      <div className="panel-card">
        <div className="section-title-row">
          <h3>AMD CPU 功耗 · 温墙 · 降压</h3>
          <span className="badge-subtle">WMI + SMU + powercfg</span>
        </div>

        <div className="tuning-slider-grid">
          <div className="tuning-row">
            <div className="tuning-label-row">
              <label htmlFor="cpu-spl">短时功耗墙 (SPL)</label>
              <strong>{cpuDraft.shortPowerWatts} W</strong>
            </div>
            <input
              id="cpu-spl"
              type="range"
              min={20}
              max={120}
              step={5}
              disabled={disabled}
              value={cpuDraft.shortPowerWatts}
              onChange={(e) => setCpuDraft({ ...cpuDraft, shortPowerWatts: Number(e.target.value) })}
            />
          </div>

          <div className="tuning-row">
            <div className="tuning-label-row">
              <label htmlFor="cpu-fppt">长时功耗墙 (FPPT)</label>
              <strong>{cpuDraft.longPowerWatts} W</strong>
            </div>
            <input
              id="cpu-fppt"
              type="range"
              min={20}
              max={120}
              step={5}
              disabled={disabled}
              value={cpuDraft.longPowerWatts}
              onChange={(e) => setCpuDraft({ ...cpuDraft, longPowerWatts: Number(e.target.value) })}
            />
          </div>

          <div className="tuning-row">
            <div className="tuning-label-row">
              <label htmlFor="cpu-tempwall">CPU 温度墙</label>
              <strong>{cpuDraft.tempWallC} °C</strong>
            </div>
            <input
              id="cpu-tempwall"
              type="range"
              min={55}
              max={105}
              step={1}
              disabled={disabled}
              value={cpuDraft.tempWallC}
              onChange={(e) => setCpuDraft({ ...cpuDraft, tempWallC: Number(e.target.value) })}
            />
          </div>

          <div className="tuning-row">
            <div className="tuning-label-row">
              <label htmlFor="cpu-co">Curve Optimizer 全核降压</label>
              <strong>{cpuDraft.curveOptimizerAllCore}</strong>
            </div>
            <input
              id="cpu-co"
              type="range"
              min={-50}
              max={0}
              step={5}
              disabled={disabled}
              value={cpuDraft.curveOptimizerAllCore}
              onChange={(e) => setCpuDraft({ ...cpuDraft, curveOptimizerAllCore: Number(e.target.value) })}
            />
          </div>

          <div className="tuning-row">
            <div className="tuning-label-row">
              <label htmlFor="cpu-maxclk">CPU 最大频率限制 (0=不限)</label>
              <strong>{cpuDraft.maxCpuClockMhz === 0 ? '不限制' : `${cpuDraft.maxCpuClockMhz} MHz`}</strong>
            </div>
            <input
              id="cpu-maxclk"
              type="range"
              min={0}
              max={5400}
              step={100}
              disabled={disabled}
              value={cpuDraft.maxCpuClockMhz}
              onChange={(e) => {
                const raw = Number(e.target.value);
                setCpuDraft({ ...cpuDraft, maxCpuClockMhz: raw > 0 && raw < 1500 ? 1500 : raw });
              }}
            />
          </div>
        </div>

        <div className="curve-controls-row">
          <button
            type="button"
            disabled={disabled}
            className={`btn-secondary ${cpuDraft.turboBoostEnabled ? 'is-toggled' : ''}`}
            onClick={() => setCpuDraft({ ...cpuDraft, turboBoostEnabled: !cpuDraft.turboBoostEnabled })}
          >
            睿频 (Turbo): {cpuDraft.turboBoostEnabled ? '开启' : '关闭'}
          </button>

          <div className="control-inline-group">
            <label htmlFor="cpu-overlay">电源覆盖</label>
            <select
              id="cpu-overlay"
              disabled={disabled}
              value={cpuDraft.powerOverlay}
              onChange={(e) =>
                setCpuDraft({ ...cpuDraft, powerOverlay: e.target.value as 'min' | 'balanced' | 'max' })
              }
            >
              <option value="min">最佳能效</option>
              <option value="balanced">平衡</option>
              <option value="max">最佳性能</option>
            </select>
          </div>

          <button type="button" disabled={disabled} className="btn-primary" onClick={() => onApplyCpu(cpuDraft)}>
            应用 CPU 调校
          </button>
        </div>
      </div>

      <div className="panel-card">
        <div className="section-title-row">
          <h3>NVIDIA GPU 超频与锁频</h3>
          <span className="badge-subtle">NvAPI + nvidia-smi</span>
        </div>

        <div className="tuning-slider-grid">
          <div className="tuning-row">
            <div className="tuning-label-row">
              <label htmlFor="gpu-core">核心频率偏移 (0 ~ +250 MHz)</label>
              <strong>+{coreOffset} MHz</strong>
            </div>
            <input
              id="gpu-core"
              type="range"
              min={0}
              max={250}
              step={10}
              disabled={disabled}
              value={coreOffset}
              onChange={(e) => setCoreOffset(Number(e.target.value))}
            />
          </div>

          <div className="tuning-row">
            <div className="tuning-label-row">
              <label htmlFor="gpu-mem">显存频率偏移 (0 ~ +1000 MHz)</label>
              <strong>+{memOffset} MHz</strong>
            </div>
            <input
              id="gpu-mem"
              type="range"
              min={0}
              max={1000}
              step={50}
              disabled={disabled}
              value={memOffset}
              onChange={(e) => setMemOffset(Number(e.target.value))}
            />
          </div>

          <div className="tuning-row">
            <div className="tuning-label-row">
              <label htmlFor="gpu-lock">GPU 锁频上限 (0=解除, 400~4000 MHz)</label>
              <strong>{gpuLockMhz === 0 ? '未锁频' : `${gpuLockMhz} MHz`}</strong>
            </div>
            <input
              id="gpu-lock"
              type="range"
              min={0}
              max={3000}
              step={50}
              disabled={disabled}
              value={gpuLockMhz}
              onChange={(e) => {
                const raw = Number(e.target.value);
                setGpuLockMhz(raw > 0 && raw < 400 ? 400 : raw);
              }}
            />
          </div>
        </div>

        <div className="curve-actions-row">
          <button
            type="button"
            disabled={disabled}
            className={`btn-secondary ${tuning.gpu.powerLimitDisabled ? 'is-toggled' : ''}`}
            onClick={onRequestDangerousGpuPower}
          >
            {tuning.gpu.powerLimitDisabled ? '显卡功耗墙已解除 (EC 0xE4)' : '解除显卡功耗墙 (高危)'}
          </button>

          <button
            type="button"
            disabled={disabled}
            className="btn-primary"
            onClick={() =>
              onApplyGpu({
                coreOffsetMhz: coreOffset,
                memoryOffsetMhz: memOffset,
                maxClockMhz: gpuLockMhz
              })
            }
          >
            应用 GPU 调校
          </button>
        </div>
      </div>
    </div>
  );
}
