// The requirement-attachment routes of the authoring area: the upload policy, the upload URL, the
// transfer to storage, completion and the read a scan is followed by. Only `core` may name an SDK
// operation or open a request of its own, so the attachment store calls this service.
import { inject, Injectable } from '@angular/core';
import {
  completeAuthoringInput,
  createAuthoringInputUploadUrl,
  getAuthoringInput,
  getAuthoringInputUploadPolicy,
  type AuthoringInputUploadPolicy,
  type AuthoringInputUploadRequest,
  type AuthoringInputView,
  type CompleteResponse,
  type UploadUrlResponse,
} from '@evidgate/sdk';

import { ApiGateway } from '../http/api-gateway';
import {
  PRESIGNED_UPLOAD,
  type PresignedUploadOutcome,
  type PresignedTransfer,
} from '../http/presigned-upload';

@Injectable({ providedIn: 'root' })
export class AuthoringAttachmentDataService {
  private readonly gateway = inject(ApiGateway);
  private readonly transport = inject(PRESIGNED_UPLOAD);

  uploadPolicy(projectId: string, signal: AbortSignal): Promise<AuthoringInputUploadPolicy> {
    return this.gateway.call((client) =>
      getAuthoringInputUploadPolicy({ client, path: { p: projectId }, signal }),
    );
  }

  requestUpload(
    projectId: string,
    body: AuthoringInputUploadRequest,
    idempotencyKey: string,
    signal: AbortSignal,
  ): Promise<UploadUrlResponse> {
    return this.gateway.call((client) =>
      createAuthoringInputUploadUrl({
        client,
        path: { p: projectId },
        body,
        headers: { 'Idempotency-Key': idempotencyKey },
        signal,
      }),
    );
  }

  send(request: PresignedTransfer): Promise<PresignedUploadOutcome> {
    return this.transport(request);
  }

  complete(
    projectId: string,
    artifactId: string,
    idempotencyKey: string,
    signal: AbortSignal,
  ): Promise<CompleteResponse> {
    return this.gateway.call((client) =>
      completeAuthoringInput({
        client,
        path: { p: projectId, a: artifactId },
        headers: { 'Idempotency-Key': idempotencyKey },
        signal,
      }),
    );
  }

  read(projectId: string, artifactId: string, signal: AbortSignal): Promise<AuthoringInputView> {
    return this.gateway.call((client) =>
      getAuthoringInput({ client, path: { p: projectId, a: artifactId }, signal }),
    );
  }
}
