"use strict";

// Snapping while dragging and resizing, ported from SnapEngine in
// ThemeEditor.Core so the browser and the desktop editor snap the same way.
// Boxes are { left, top, width, height } in display pixels.

const Snap = (() => {
  function verticalLines(targets, w, h) {
    const lines = [
      { position: 0, from: 0, to: h },
      { position: w / 2, from: 0, to: h },
      { position: w, from: 0, to: h },
    ];
    for (const b of targets) {
      lines.push({ position: b.left, from: b.top, to: b.top + b.height });
      lines.push({ position: b.left + b.width / 2, from: b.top, to: b.top + b.height });
      lines.push({ position: b.left + b.width, from: b.top, to: b.top + b.height });
    }
    return lines;
  }

  function horizontalLines(targets, w, h) {
    const lines = [
      { position: 0, from: 0, to: w },
      { position: h / 2, from: 0, to: w },
      { position: h, from: 0, to: w },
    ];
    for (const b of targets) {
      lines.push({ position: b.top, from: b.left, to: b.left + b.width });
      lines.push({ position: b.top + b.height / 2, from: b.left, to: b.left + b.width });
      lines.push({ position: b.top + b.height, from: b.left, to: b.left + b.width });
    }
    return lines;
  }

  // Smallest offset that puts one of `own` on a line, within the threshold.
  function best(own, lines, threshold) {
    let delta = Infinity, line = null;
    for (const l of lines)
      for (const p of own) {
        const d = l.position - p;
        if (Math.abs(d) <= threshold && Math.abs(d) < Math.abs(delta)) { delta = d; line = l; }
      }
    return line ? { delta, line } : { delta: 0, line: null };
  }

  function stretch(line, box, vertical) {
    return vertical
      ? { vertical, position: line.position, from: Math.min(line.from, box.top), to: Math.max(line.to, box.top + box.height) }
      : { vertical, position: line.position, from: Math.min(line.from, box.left), to: Math.max(line.to, box.left + box.width) };
  }

  function move(moving, targets, w, h, threshold) {
    const xs = [moving.left, moving.left + moving.width / 2, moving.left + moving.width];
    const ys = [moving.top, moving.top + moving.height / 2, moving.top + moving.height];
    const x = best(xs, verticalLines(targets, w, h), threshold);
    const y = best(ys, horizontalLines(targets, w, h), threshold);
    const dx = Math.round(x.delta), dy = Math.round(y.delta);
    const snapped = { ...moving, left: moving.left + dx, top: moving.top + dy };
    const guides = [];
    if (x.line) guides.push(stretch(x.line, snapped, true));
    if (y.line) guides.push(stretch(y.line, snapped, false));
    return { dx, dy, guides };
  }

  function resize(box, snapRight, snapBottom, targets, w, h, threshold) {
    let width = box.width, height = box.height;
    const guides = [];
    if (snapRight) {
      const r = best([box.left + box.width], verticalLines(targets, w, h), threshold);
      width += Math.round(r.delta);
      if (r.line) guides.push(stretch(r.line, { ...box, width }, true));
    }
    if (snapBottom) {
      const r = best([box.top + box.height], horizontalLines(targets, w, h), threshold);
      height += Math.round(r.delta);
      if (r.line) guides.push(stretch(r.line, { ...box, height }, false));
    }
    return { width: Math.max(1, width), height: Math.max(1, height), guides };
  }

  return { move, resize };
})();
