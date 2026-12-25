import type { components } from "@karry/api-client";

type Schemas = components["schemas"];

export type Transfer = Schemas["StockTransferResponse"];
export type TransferLine = Schemas["StockTransferLineResponse"];
export type Destination = Schemas["TransferDestination"];
export type TransferInput = Schemas["StockTransferRequest"];
export type ArrivedLine = Schemas["ArrivedLineInput"];
export type ExtraGoods = Schemas["ExtraGoods"];
export type TransferReceipt = Schemas["TransferReceiptRequest"];
export type TransferSettlementInput = Schemas["TransferSettlementInput"];
