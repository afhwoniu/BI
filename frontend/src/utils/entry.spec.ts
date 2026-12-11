import { describe, expect, it } from 'vitest'
import { isViewOnlyPermissionList } from '@/utils/permission'

/** 登录后落在哪（门户还是工作台）的判定核心：一份权限码是不是「只读账号」 */
describe('isViewOnlyPermissionList', () => {
  it('数据查看者的权限全是查看类（含 ai.use）：是只读账号', () => {
    expect(isViewOnlyPermissionList([
      'chart.view', 'panel.view', 'report.view', 'kpi.view',
      'alert.view', 'knowledge.view', 'portal.view', 'ai.use'
    ])).toBe(true)
  })

  it('带任何设计 / 管理权限：不是只读账号', () => {
    expect(isViewOnlyPermissionList(['chart.view', 'chart.design'])).toBe(false)
    expect(isViewOnlyPermissionList(['report.view', 'publish.manage'])).toBe(false)
    expect(isViewOnlyPermissionList(['user.manage'])).toBe(false)
  })

  it('带 *（全部权限，如管理员）：不是只读账号', () => {
    expect(isViewOnlyPermissionList(['*'])).toBe(false)
  })

  it('权限列表拿不到（旧后端）或为空：按不是只读处理，进工作台最安全', () => {
    expect(isViewOnlyPermissionList(null)).toBe(false)
    expect(isViewOnlyPermissionList([])).toBe(false)
  })

  it('混合大小写也能识别（后端归一化成小写，这里再兜一道）', () => {
    expect(isViewOnlyPermissionList(['Chart.View', 'AI.USE'])).toBe(true)
  })
})
