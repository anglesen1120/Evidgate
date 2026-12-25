// The attachment service stub and files the attachment, store and page specs share. Spec-only.
import type {
  AuthoringInputUploadPolicy,
  AuthoringInputView,
  CompleteResponse,
  UploadUrlResponse,
} from '@evidgate/sdk';
import { vi } from 'vitest';

import type { AuthoringAttachmentDataService } from '../../../core/data/authoring-attachment-data.service';

export const ARTIFACT = '018f0000-0000-7000-8000-0000c7480001';
export const DOCX = 'application/vnd.openxmlformats-officedocument.wordprocessingml.document';

export const POLICY: AuthoringInputUploadPolicy = {
  kinds: [
    {
      kind: 'requirement_document',
      enabled: true,
      max_bytes: 1024,
      media_types: [DOCX, 'application/pdf'],
    },
    {
      kind: 'requirement_image',
      enabled: true,
      max_bytes: 512,
      media_types: ['image/png', 'image/jpeg', 'image/webp'],
    },
  ],
};

export const UPLOAD_URL: UploadUrlResponse = {
  artifact_id: ARTIFACT,
  object_key: 'synthetic/staging',
  upload_url: 'https://storage.invalid/put?signature=synthetic',
  required_headers: { 'Content-Type': 'application/pdf' },
  expires_at: '2030-01-01T00:00:00Z',
  sensitivity: 'sensitive',
};

export const COMPLETED: CompleteResponse = {
  artifact_id: ARTIFACT,
  state: 'ready',
  bytes: 4,
  scan_state: 'pending',
  failure_code: null,
};

export function view(overrides: Partial<AuthoringInputView> = {}): AuthoringInputView {
  return {
    artifact_id: ARTIFACT,
    kind: 'requirement_document',
    media_type: 'application/pdf',
    file_name: 'synthetic.pdf',
    bytes: 4,
    state: 'ready',
    scan_state: 'clean',
    failure_code: null,
    created_at: '2026-12-20T00:00:00Z',
    ...overrides,
  };
}

export function synthetic(name = 'synthetic.pdf', type = 'application/pdf', size = 4): File {
  return new File(['x'.repeat(size)], name, { type });
}

/** Every step succeeds; a spec overrides the call it is about. */
export function attachmentStub() {
  return {
    uploadPolicy: vi.fn<AuthoringAttachmentDataService['uploadPolicy']>(() =>
      Promise.resolve(POLICY),
    ),
    requestUpload: vi.fn<AuthoringAttachmentDataService['requestUpload']>(() =>
      Promise.resolve(UPLOAD_URL),
    ),
    send: vi.fn<AuthoringAttachmentDataService['send']>(() => Promise.resolve({ kind: 'sent' })),
    complete: vi.fn<AuthoringAttachmentDataService['complete']>(() => Promise.resolve(COMPLETED)),
    read: vi.fn<AuthoringAttachmentDataService['read']>(() => Promise.resolve(view())),
  };
}
