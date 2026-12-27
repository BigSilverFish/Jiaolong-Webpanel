import type { TelemetrySnapshot } from '../types';
import { Sparkline } from './Sparkline';

export interface TelemetryHistory {
  cpuTemp: number[];
  gpuTemp: number[];
  cpuFan: number[];
  ramPercent: number[];
}

interface TelemetryDeckProps {
  telemetry: TelemetrySnapshot | null;
  history: TelemetryHistory;
}

function getTempClass(temp: number): string {
  if (temp >= 88) return 'metric-danger';
  if (temp >= 75) return 'metric-warn';
  return 'metric-cool';
}

export function TelemetryDeck({ telemetry, history }: TelemetryDeckProps) {
  if (!telemetry) {
    return (
      <section className="telemetry-grid" aria-label="硬件遥测">
        <div className="panel-card skeleton-card">正在等待遥测数据…</div>
      </section>
    );
  }

  const { cpu, gpu, fans, memory, disk, power } = telemetry;

  return (
    <section className="telemetry-grid" aria-label="硬件遥测">
      <article className="panel-card metric-card">
        <header className="card-head">
          <div>
            <span className="eyebrow">PROCESSOR</span>
            <h2>CPU</h2>
          </div>
          <span className={`temp-readout ${getTempClass(cpu.temperatureC)}`}>
            {cpu.temperatureC.toFixed(1)}<small>°C</small>
          </span>
        </header>
        <p className="hw-name" title={cpu.name}>{cpu.name}</p>
        <div className="stat-row">
          <div className="stat-item">
            <span className="stat-label">占用</span>
            <strong>{cpu.usagePercent.toFixed(0)}%</strong>
          </div>
          <div className="stat-item">
            <span className="stat-label">频率</span>
            <strong>{cpu.clockMhz > 0 ? `${cpu.clockMhz.toFixed(0)} MHz` : '--'}</strong>
          </div>
          <div className="stat-item">
            <span className="stat-label">功耗</span>
            <strong>{cpu.powerWatts > 0 ? `${cpu.powerWatts.toFixed(1)} W` : '--'}</strong>
          </div>
        </div>
        <Sparkline
          values={history.cpuTemp}
          min={30}
          max={105}
          color="#00e5ff"
          label="CPU 温度近 60 秒趋势"
        />
      </article>

      <article className="panel-card metric-card">
        <header className="card-head">
          <div>
            <span className="eyebrow">GRAPHICS</span>
            <h2>GPU</h2>
          </div>
          <span className={`temp-readout ${getTempClass(gpu.temperatureC)}`}>
            {gpu.temperatureC.toFixed(1)}<small>°C</small>
          </span>
        </header>
        <p className="hw-name" title={gpu.name}>{gpu.name}</p>
        <div className="stat-row">
          <div className="stat-item">
            <span className="stat-label">占用</span>
            <strong>{gpu.usagePercent.toFixed(0)}%</strong>
          </div>
          <div className="stat-item">
            <span className="stat-label">频率</span>
            <strong>{gpu.clockMhz > 0 ? `${gpu.clockMhz.toFixed(0)} MHz` : '--'}</strong>
          </div>
          <div className="stat-item">
            <span className="stat-label">功耗</span>
            <strong>{gpu.powerWatts > 0 ? `${gpu.powerWatts.toFixed(1)} W` : '--'}</strong>
          </div>
        </div>
        <div className="vram-bar">
          <span>
            显存 {gpu.memoryTotalMb > 0 ? `${(gpu.memoryUsedMb / 1024).toFixed(1)} / ${(gpu.memoryTotalMb / 1024).toFixed(1)} GB` : '--'}
          </span>
          <progress
            max={Math.max(1, gpu.memoryTotalMb)}
            value={gpu.memoryUsedMb}
            aria-label="显存使用率"
          />
        </div>
        <Sparkline
          values={history.gpuTemp}
          min={30}
          max={100}
          color="#a855f7"
          label="GPU 温度近 60 秒趋势"
        />
      </article>

      <article className="panel-card metric-card">
        <header className="card-head">
          <div>
            <span className="eyebrow">THERMAL</span>
            <h2>双风扇转速</h2>
          </div>
          <span className="badge-subtle">源: {fans.source.toUpperCase()}</span>
        </header>
        <div className="fan-pair">
          <div className="fan-box">
            <span className="stat-label">CPU 风扇</span>
            <strong className="rpm-num">
              {fans.cpuRpm >= 0 ? fans.cpuRpm : '--'} <small>RPM</small>
            </strong>
          </div>
          <div className="fan-box">
            <span className="stat-label">GPU 风扇</span>
            <strong className="rpm-num">
              {fans.gpuRpm >= 0 ? fans.gpuRpm : '--'} <small>RPM</small>
            </strong>
          </div>
        </div>
        <Sparkline
          values={history.cpuFan}
          min={0}
          max={6500}
          color="#22c55e"
          label="风扇转速近 60 秒趋势"
        />
      </article>

      <article className="panel-card metric-card">
        <header className="card-head">
          <div>
            <span className="eyebrow">SYSTEM</span>
            <h2>内存 · 磁盘 · 电源</h2>
          </div>
          <span className="badge-subtle">
            {power.acType === 'typec' ? 'PD Type-C' : power.acType === 'dc' ? '原装电源' : '电源未知'}
          </span>
        </header>
        <div className="sys-bars">
          <div className="sys-bar-row">
            <div className="sys-bar-label">
              <span>内存占用 ({memory.usagePercent.toFixed(0)}%)</span>
              <strong>{memory.usedGb.toFixed(1)} / {memory.totalGb.toFixed(1)} GB</strong>
            </div>
            <progress max={100} value={memory.usagePercent} aria-label="内存占用率" />
          </div>
          <div className="sys-bar-row">
            <div className="sys-bar-label">
              <span>固定磁盘 ({disk.usagePercent.toFixed(0)}%)</span>
              <strong>{disk.usedGb.toFixed(0)} / {disk.totalGb.toFixed(0)} GB</strong>
            </div>
            <progress max={100} value={disk.usagePercent} aria-label="磁盘占用率" />
          </div>
        </div>
        <Sparkline
          values={history.ramPercent}
          min={0}
          max={100}
          color="#38bdf8"
          label="内存占用近 60 秒趋势"
        />
      </article>
    </section>
  );
}
