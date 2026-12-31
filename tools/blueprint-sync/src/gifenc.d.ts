declare module "gifenc" {
  export interface FrameOptions {
    readonly palette: readonly (readonly number[])[];
    readonly delay: number;
    readonly repeat: number;
  }

  export interface Encoder {
    writeFrame(indexed: Uint8Array, width: number, height: number, options: FrameOptions): void;
    finish(): void;
    bytes(): Uint8Array;
  }

  export function GIFEncoder(): Encoder;
}
