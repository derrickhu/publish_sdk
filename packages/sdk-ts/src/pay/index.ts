import type { PublishPayOrderRequest, PublishPayOrderResult } from '../types';

/**
 * Phase 2 发行支付模块占位：
 * 后续接入微信米大师（IAP）、抖音小游戏支付、渠道支付时在此统一收口，
 * 保持与 PublishAuth 相同的跨平台 Adapter 架构，且与旁路经分物理隔离。
 */
export interface PublishPayClient {
  pay(order: PublishPayOrderRequest): Promise<PublishPayOrderResult>;
}
