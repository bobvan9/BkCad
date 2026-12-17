/**
 * Points PDF.js's standard CJK font substitutions at the bundled display face.
 *
 * pdfjs-dist builds each unembedded CJK standard font (SimSun, 宋体, STSong, MSung, ...) from
 * local() faces and, when the reader's machine has none, falls to the browser's generic family
 * (tofu on a Windows without CJK fonts). The entries in its substitutionMap support a `path`
 * that generateFont() appends as url(<standardFontDataUrl><path>); pdfjs-dist ships no `path`
 * for them, so vite.config.js rewrites the worker module with the ones below.
 */

export const CJK_FALLBACK_URL = 'cjk/NotoSansSC-Regular.ttf';

// The `local` lists of the CJK entries in substitutionMap (pdfjs-dist 6.3.289); SimSun,
// SimHei, KaiTi, FangSong, SimLi, HeiseiMin-W3, HeiseiKakuGo-W5, STSong-Light, STHeiti-Regular,
// MSung-Light, MHei-Medium, HYSMyeongJo-Medium and HYGoThic-Medium.
const FAMILY_ANCHORS = [
  '  local: ["SimSun", "SimSun Regular", "NSimSun"],',
  '  local: ["SimHei", "SimHei Regular"],',
  '  local: ["KaiTi", "SimKai", "SimKai Regular"],',
  '  local: ["FangSong", "SimFang", "SimFang Regular"],',
  '  local: ["SimLi", "SimLi Regular"],',
  '  local: ["Hiragino Mincho ProN", "Hiragino Mincho Pro", "Yu Mincho", "YuMincho", "Source Han Serif JP", "Noto Serif JP", "Noto Serif CJK JP", "IPAexMincho", "IPAMincho", "Takao Mincho", "MS Mincho", "MS PMincho"],',
  '  local: ["Hiragino Kaku Gothic ProN", "Hiragino Kaku Gothic Pro", "Hiragino Sans", "Yu Gothic", "YuGothic", "Source Han Sans JP", "Noto Sans JP", "Noto Sans CJK JP", "IPAexGothic", "IPAGothic", "Takao Gothic", "Meiryo", "MS Gothic", "MS PGothic"],',
  '  local: ["STSong", "Songti SC", "Source Han Serif SC", "Source Han Serif CN", "Noto Serif SC", "Noto Serif CJK SC", "AR PL UMing CN", "SimSun", "NSimSun"],',
  '  local: ["STHeiti", "Heiti SC", "PingFang SC", "Source Han Sans SC", "Source Han Sans CN", "Noto Sans SC", "Noto Sans CJK SC", "Microsoft YaHei", "SimHei", "WenQuanYi Zen Hei"],',
  '  local: ["Songti TC", "LiSong Pro", "Source Han Serif TC", "Source Han Serif TW", "Noto Serif TC", "Noto Serif CJK TC", "AR PL UMing TW", "PMingLiU", "MingLiU", "MingLiU_HKSCS"],',
  '  local: ["Heiti TC", "STHeiti", "Source Han Sans TC", "Source Han Sans TW", "Noto Sans TC", "Noto Sans CJK TC", "PingFang TC", "Microsoft JhengHei"],',
  '  local: ["AppleMyungjo", "Source Han Serif KR", "Noto Serif KR", "Noto Serif CJK KR", "Nanum Myeongjo", "Batang"],',
  '  local: ["Apple SD Gothic Neo", "AppleGothic", "Source Han Sans KR", "Noto Sans KR", "Noto Sans CJK KR", "Nanum Gothic", "Malgun Gothic", "Dotum", "Gulim"],',
];
// HYGoThic-Bold and AdobeGothicStd-Bold alias the Korean sans entry with style BOLD.
const BOLD_ALIAS_ANCHOR = '  alias: "HYGoThic-Medium",\n  style: BOLD';
const BOLD_ALIAS_COUNT = 2;

/** The worker source with `path` added to every CJK substitution entry; throws if any is missing. */
export function patchCjkFallbackSource(code) {
  const path = `\n  path: "${CJK_FALLBACK_URL}",`;
  let patched = code;
  for (const anchor of FAMILY_ANCHORS) {
    if (patched.split(anchor).length !== 2)
      throw new Error(`Expected one PDF.js substitution entry like: ${anchor}`);
    patched = patched.replace(anchor, anchor + path);
  }
  const aliases = patched.split(BOLD_ALIAS_ANCHOR).length - 1;
  if (aliases !== BOLD_ALIAS_COUNT)
    throw new Error(`Expected ${BOLD_ALIAS_COUNT} bold PDF.js substitution aliases, found ${aliases}`);
  patched = patched.replaceAll(BOLD_ALIAS_ANCHOR, `  alias: "HYGoThic-Medium",${path}\n  style: BOLD`);
  return patched;
}
