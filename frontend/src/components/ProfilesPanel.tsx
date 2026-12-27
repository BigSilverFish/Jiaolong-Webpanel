import { useState } from 'react';
import type { SceneProfile } from '../types';

interface ProfilesPanelProps {
  profiles: SceneProfile[];
  writeUnlocked: boolean;
  busy: boolean;
  onUnlockRequest: () => void;
  onApplyProfile: (id: string) => void;
  onSaveProfile: (name: string, description?: string) => Promise<void>;
  onDeleteProfile: (id: string) => void;
}

export function ProfilesPanel({
  profiles,
  writeUnlocked,
  busy,
  onUnlockRequest,
  onApplyProfile,
  onSaveProfile,
  onDeleteProfile
}: ProfilesPanelProps) {
  const [name, setName] = useState('');
  const [desc, setDesc] = useState('');
  const disabled = !writeUnlocked || busy;

  const handleSave = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!name.trim()) return;
    await onSaveProfile(name.trim(), desc.trim() || undefined);
    setName('');
    setDesc('');
  };

  return (
    <div className="tab-card-stack">
      {!writeUnlocked && (
        <div className="lock-banner">
          <div>
            <strong>场景预设只读模式</strong>
            <p>解锁后可一键切换预设，或把当前调校保存为新预设。</p>
          </div>
          <button type="button" className="btn-primary" onClick={onUnlockRequest}>
            解锁控制
          </button>
        </div>
      )}

      <div className="panel-card">
        <div className="section-title-row">
          <h3>一键场景预设</h3>
          <span className="badge-subtle">联动模式 + 曲线 + 超频</span>
        </div>

        <div className="profile-list">
          {profiles.map((p) => (
            <article key={p.id} className="profile-item">
              <div className="profile-info">
                <div className="profile-head">
                  <strong>{p.name}</strong>
                  <span className="badge-subtle">{p.builtIn ? '内置' : '自定义'}</span>
                </div>
                <p className="muted-copy">{p.description}</p>
                <div className="profile-tags">
                  <span>模式: {p.performanceMode}</span>
                  <span>曲线: {p.fanCurve.enabled ? '开启' : '关闭'}</span>
                  <span>CPU: {p.cpu.longPowerWatts}W / CO {p.cpu.curveOptimizerAllCore}</span>
                  <span>GPU: +{p.gpu.coreOffsetMhz}/+{p.gpu.memoryOffsetMhz}</span>
                </div>
              </div>
              <div className="profile-actions">
                <button
                  type="button"
                  disabled={disabled}
                  className="btn-primary"
                  onClick={() => onApplyProfile(p.id)}
                >
                  应用
                </button>
                {!p.builtIn && (
                  <button
                    type="button"
                    disabled={disabled}
                    className="btn-mini"
                    onClick={() => onDeleteProfile(p.id)}
                  >
                    删除
                  </button>
                )}
              </div>
            </article>
          ))}
        </div>
      </div>

      <div className="panel-card">
        <div className="section-title-row">
          <h3>保存当前状态为新预设</h3>
        </div>
        <form className="save-profile-form" onSubmit={handleSave}>
          <input
            type="text"
            placeholder="预设名称（如：黑神话高帧）"
            disabled={disabled}
            value={name}
            onChange={(e) => setName(e.target.value)}
          />
          <input
            type="text"
            placeholder="备注说明（可选）"
            disabled={disabled}
            value={desc}
            onChange={(e) => setDesc(e.target.value)}
          />
          <button type="submit" disabled={disabled || !name.trim()} className="btn-primary">
            保存当前配置
          </button>
        </form>
      </div>
    </div>
  );
}
