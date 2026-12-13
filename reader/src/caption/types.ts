export type CaptionStyleId =
  | 'classic'
  | 'glow'
  | 'depth'
  | 'stagger'
  | 'quote'
  | 'cinema'
  | 'typewriter'
  | 'marker'
  | 'wave'
  | 'swiss'
  | 'matrix'
  | 'mist'
  | 'verse'
  | 'ink'
  | 'prism'
  | 'stage'
  | 'margin';

export type CaptionSubMode = 'auto' | 'translation' | 'next_line' | 'meta';
export type CaptionWeightMode = 'auto' | 'regular' | 'medium' | 'semibold' | 'bold';

export interface CaptionTokenSpan {
  text: string;
  startRatio: number;
  endRatio: number;
  isWhitespace?: boolean;
}

export interface CaptionLinePayload {
  text: string;
  prevText?: string;
  nextText?: string;
  trans?: string;
  speaker?: string;
  speakerSide?: 'left' | 'right';
  speakerAvatar?: string;
  speakerColor?: string;
  bookTitle?: string;
  chapter?: string;
  timeLabel?: string;
  seqLabel?: string;
  lineIndex?: number;
  tokens?: CaptionTokenSpan[];
}

export interface CaptionStyleParams {
  // classic
  palette?: 'jade' | 'sky' | 'sunset' | 'sakura' | 'frost' | 'custom';
  staggered?: boolean;
  customTop?: string;
  customBot?: string;
  // glow
  floatLift?: boolean;
  // depth
  depthBlur?: boolean;
  centered?: boolean;
  // stagger
  beam?: boolean;
  softStandby?: boolean;
  // quote
  mistReveal?: boolean;
  eyebrow?: boolean;
  // cinema
  filmStamp?: boolean;
  warmTint?: boolean;
  // typewriter
  paperSlip?: boolean;
  stamp?: boolean;
  // marker
  underlineOnly?: boolean;
  // wave
  bars?: number;
  // swiss
  indexTag?: boolean;
  // matrix
  ledDot?: boolean;
  pixelBar?: boolean;
  // mist
  fogAmount?: number;
  // verse
  ornament?: boolean;
  // ink
  glow?: number;
  lift?: number;
  progressThread?: boolean;
  // prism
  blurPeek?: boolean;
  slantSub?: boolean;
  langBadge?: boolean;
  // stage
  waveform?: boolean;
  shimmer?: boolean;
  // margin
  dockSide?: 'left' | 'right';
  metaTag?: boolean;
}

export interface CaptionLabelsPayload {
  prismPeek?: string;
  prismBilingual?: string;
  nextLine?: string;
  reading?: string;
  prevLine?: string;
  brand?: string;
}

export interface CaptionConfigPayload {
  fontId?: string;
  customFontFamily?: string;
  fontSize?: number;
  weightMode?: CaptionWeightMode;
  tracking?: number; // hundredths of em (e.g. 2 => 0.02em)
  rows?: number;
  subMode?: CaptionSubMode;
  unreadOpacity?: number; // 15..88
  accentHex?: string; // '#RRGGBB' or '' for style default
  styleParams?: CaptionStyleParams;
}

export interface CaptionStatePayload {
  style: CaptionStyleId;
  config?: CaptionConfigPayload;
  line: CaptionLinePayload;
  demoLines?: CaptionLinePayload[];
  labels?: CaptionLabelsPayload;
  uiLang?: string;
  playing?: boolean;
  progress?: number;
  lightBg?: boolean;
  lit?: boolean;
  altPeek?: boolean;
  animateLine?: boolean;
  previewMode?: boolean;
  compact?: boolean;
  centered?: boolean;
  customFontFaceCss?: string;
}

export interface CaptionBridgeApi {
  updateState(state: CaptionStatePayload): void;
  setProgress(progress: number): void;
  setPlaying(playing: boolean): void;
  setLit(lit: boolean): void;
  setAltPeek(altPeek: boolean): void;
  setDemo(enabled: boolean): void;
  getMeasure(): { width: number; height: number };
  readonly styles: readonly CaptionStyleId[];
}

declare global {
  interface Window {
    yyCaption?: CaptionBridgeApi;
  }
}
