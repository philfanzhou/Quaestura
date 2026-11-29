import httpClient from './httpClient'
import type { Knowledge, CreateKnowledgeRequest, PagedResult, MutationResult } from '../types'

const queue = '/admin/knowledge-change-requests'

export interface ReviewItem {
  request: {
    id: string
    knowledgeId: string
    originalName: string
    originalDescription: string | null
    proposedName: string
    proposedDescription: string | null
    submittedBy: string
    submittedAt: string
  }
  currentName: string | null
  currentDescription: string | null
  referenceCount: number
  isStale: boolean
}

export const knowledgeApi = {
  async propose(id: string, changes: { name?: string; description?: string | null }): Promise<string> {
    const response = await httpClient.post<{ data: { id: string } }>(`/admin/knowledges/${id}/change-requests`, changes)
    return response.data.data.id
  },
  async pending(page: number) {
    const response = await httpClient.get<{ data: ReviewItem[]; hasMore: boolean }>(queue, { params: { page } })
    return response.data
  },
  async approve(id: string) {
    await httpClient.post(`${queue}/${id}/approve`)
  },
  async reject(id: string, reason: string) {
    await httpClient.post(`${queue}/${id}/reject`, { reason })
  },
  async list(params: { parentId?: string; grade?: number; subject?: number; name?: string; page?: number; size?: number }): Promise<PagedResult<Knowledge>> {
    const response = await httpClient.get<PagedResult<Knowledge>>('/admin/knowledges', { params })
    return response.data
  },
  async upsert(request: CreateKnowledgeRequest): Promise<MutationResult> {
    const response = await httpClient.post<MutationResult>('/admin/knowledges', request)
    return response.data
  },
  async delete(id: string): Promise<MutationResult> {
    const response = await httpClient.delete<MutationResult>(`/admin/knowledges/${id}`)
    return response.data
  },
}
