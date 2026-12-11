/**
 * 管理员只读内容查看的分区定义(S09)。纯函数/常量,便于 Jest 单测。
 *
 * 分区与授权令牌权限的对应关系(后端 Identity 签发口径:User 角色的 *.read):
 *  tracker   → jobs.read          求职跟踪(投递列表)
 *  playbook  → interviews.read    实战机经(条目、转写稿、录音回放)
 *  techstack → knowledge.read     技术栈(知识条目)
 *  practice  → mock.read          练习(素材树、录音回放)
 *  mock      → mock.read          模拟面试(会话列表)
 *  analytics → analytics.read     数据分析(仪表盘)
 * 本文件不含任何写操作;视图只读,写控件一律不渲染。
 */

export const CONTENT_VIEW_AREAS = ['tracker', 'playbook', 'techstack', 'practice', 'mock', 'analytics'] as const;

export type ContentViewArea = typeof CONTENT_VIEW_AREAS[number];

/** 授权令牌携带的只读权限(User 角色的 *.read),与 Identity 签发口径一致。 */
export const CONTENT_GRANT_READ_PERMISSIONS: readonly string[] = [
  'jobs.read', 'interviews.read', 'knowledge.read', 'mock.read', 'analytics.read'
];

/** 每个分区所需的读权限点。 */
export const CONTENT_VIEW_AREA_PERMISSION: Readonly<Record<ContentViewArea, string>> = {
  tracker: 'jobs.read',
  playbook: 'interviews.read',
  techstack: 'knowledge.read',
  practice: 'mock.read',
  mock: 'mock.read',
  analytics: 'analytics.read'
};

/** 分区标签的 i18n 键(zh/en/fr 三语均在 i18n.service.ts 中定义)。 */
export const CONTENT_VIEW_AREA_LABEL_KEY: Readonly<Record<ContentViewArea, string>> = {
  tracker: 'admin.content.trackerTab',
  playbook: 'admin.content.playbookTab',
  techstack: 'admin.content.techstackTab',
  practice: 'admin.content.practiceTab',
  mock: 'admin.content.mockTab',
  analytics: 'admin.content.analyticsTab'
};

export const DEFAULT_CONTENT_VIEW_AREA: ContentViewArea = 'tracker';

export function isContentViewArea(value: unknown): value is ContentViewArea {
  return typeof value === 'string' && (CONTENT_VIEW_AREAS as readonly string[]).includes(value);
}

/** 解析分区参数(如 ?tab=),非法或缺省时回落到默认分区。 */
export function resolveContentViewArea(value: unknown): ContentViewArea {
  return isContentViewArea(value) ? value : DEFAULT_CONTENT_VIEW_AREA;
}
