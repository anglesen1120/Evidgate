// Words that mark a step as one that changes or spends something real. The generator checks
// such a target but never clicks it: a wrong guess here costs a missed click, a miss costs data.

const edge = (alternatives: string): RegExp =>
  new RegExp(`(?<![\\p{L}\\p{N}])(?:${alternatives})(?![\\p{L}\\p{N}])`, 'u');

const englishWords = edge(
  [
    'delet(?:e|es|ed|ing)',
    'remov(?:e|es|ed|ing)',
    'pay|pays|paying|paid|payments?',
    'purchas(?:e|es|ed|ing)',
    'buy|buys|buying|bought',
    'send|sends|sending|sent',
    'transfer(?:s|red|ring)?',
    'refund(?:s|ed|ing)?',
    'submit(?:s|ted|ting)? (?:the |an? |my |your )?orders?',
  ].join('|'),
);

const vietnameseWords = edge(
  ['xóa', 'xoá', 'thanh toán', 'mua', 'gửi', 'chuyển tiền', 'hoàn tiền', 'hủy', 'huỷ'].join('|'),
);

// The same words without tone marks, for text typed without them.
const foldedVietnameseWords = edge(
  ['xoa', 'thanh toan', 'mua', 'gui', 'chuyen tien', 'hoan tien', 'huy'].join('|'),
);

function foldMarks(text: string): string {
  return text.normalize('NFD').replace(/\p{M}/gu, '').replace(/đ/g, 'd').replace(/Đ/g, 'D');
}

/** True when any of the texts (step wording, target name) names a destructive action. */
export function isDestructive(...texts: readonly string[]): boolean {
  return texts.some((text) => {
    const lower = text.normalize('NFC').toLowerCase();
    return (
      englishWords.test(lower) ||
      vietnameseWords.test(lower) ||
      foldedVietnameseWords.test(foldMarks(lower))
    );
  });
}
