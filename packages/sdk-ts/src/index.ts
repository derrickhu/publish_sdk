export { PublishAuth, PublishAuthClient, DEFAULT_PUBLISH_AUTH_BASE_URL } from './auth/PublishAuth';
export { createAutoMiniGameAdapters, detectPublishPlatform } from './adapters/minigame';
export type { PublishPayClient } from './pay/index';
export type {
  PublishAuthInitOptions,
  PublishHostLoginAdapter,
  PublishLoginCodeResult,
  PublishPayOrderRequest,
  PublishPayOrderResult,
  PublishPlatform,
  PublishSession,
  PublishStorageAdapter,
  PublishTransportAdapter,
} from './types';
