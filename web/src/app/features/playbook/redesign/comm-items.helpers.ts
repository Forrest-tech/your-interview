import { Communication, InterviewAsset } from '../../../core/models/api.models';
import { AssetMeta, CommItem, safeJson } from './v2.models';

/**
 * 沟通记录 / 条目级材料 → Playbook 统一展示模型(CommItem)。
 *
 * S28:原先挂在 PlaybookV2Api 上的静态方法,随 playbook-v2.api.ts 删除后迁到这里。
 * 数据源已统一为 JobsApiService 的 Communication(Tracker 与 Playbook 共用同一端点)。
 */

/** Communication(Jobs 侧沟通记录) → 统一展示模型。 */
export function commFromJobs(c: Communication): CommItem {
  const meta = safeJson<AssetMeta>(c.metaJson) ?? {};
  return {
    source: 'jobs',
    id: c.id,
    type: c.type,
    subject: c.subject,
    content: c.content,
    contactName: c.contactName,
    occurredAt: c.occurredAt,
    meta,
    handlingStatus: c.handlingStatus ?? meta.handlingStatus ?? null,
    assetId: (meta as unknown as { assetId?: string }).assetId
  };
}

/** 条目级材料(无关联投递时)→ 统一展示模型。 */
export function commFromAsset(a: InterviewAsset & { transcriptPreview?: string }): CommItem {
  const meta = safeJson<AssetMeta>(a.metaJson) ?? {};
  return {
    source: 'asset',
    id: a.id,
    type: a.kind,
    subject: meta.subject ?? a.fileName,
    content: a.transcriptText ?? '',
    contactName: meta.from ?? null,
    occurredAt: meta.date ?? a.uploadedAt,
    meta,
    handlingStatus: meta.handlingStatus ?? null,
    assetId: a.id
  };
}

/** 未处理判定:提取到安排且状态未落定。 */
export function isPending(c: CommItem): boolean {
  return !!c.meta.arrangement && c.handlingStatus !== 'Done' && c.handlingStatus !== 'Ignored';
}
