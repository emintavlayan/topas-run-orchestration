import React from "react";

/// Renders already calculated dose summaries as accessible SVG box plots and exports the same values.
export default function PatientDoseChart({ rows, step, unit }) {
    const populated = rows.filter(row => row.stats);
    if (!populated.length) return null;
    const lo = Math.min(...populated.map(row => row.stats.p05), ...(unit === "%" ? [100] : []));
    const hi = Math.max(...populated.map(row => row.stats.p95), ...(unit === "%" ? [100] : []));
    if (!Number.isFinite(lo) || !Number.isFinite(hi)) return <p>Invalid displayed dose scale.</p>;
    const pad = (hi - lo) * 0.08 || Math.max(0.01, Math.abs(hi) * 0.05);
    const min = Math.max(0, lo - pad);
    const max = hi + pad;
    if (!Number.isFinite(max) || max <= min) return <p>Invalid displayed dose range.</p>;
    const width = Math.max(860, rows.length * 22 + 105), height = 340;
    const left = 72, right = 18, top = 18, bottom = 54;
    const slot = (width - left - right) / (rows.length + 0.5);
    const x = i => left + slot * (i + 0.5 + (i === rows.length - 1 ? 0.5 : 0));
    const y = value => top + (max - value) / (max - min) * (height - top - bottom);
    const format = value => Number(value.toPrecision(5)).toString();
    const columns = ["count", "volume", "mean", "sd", "min", "p05", "q1", "median", "q3", "p95", "max"];

    /// Downloads all displayed summaries, including empty angular strips, without raw patient coordinates.
    function download() {
        const heading = ["strip_centre_deg", "dose_unit", "sample_count", "volume_mm3", "mean", "sd", "min", "p05", "p25", "median", "p75", "p95", "max"];
        const lines = rows.map(row => [row.label, unit, ...columns.map(key => row.stats ? row.stats[key] : "")].join(","));
        const blob = new Blob([[heading.join(","), ...lines].join("\n") + "\n"], { type: "text/csv;charset=utf-8" });
        const url = URL.createObjectURL(blob);
        const anchor = document.createElement("a");
        anchor.href = url;
        anchor.download = "circumferential-dose-" + step + "deg.csv";
        document.body.appendChild(anchor);
        anchor.click();
        anchor.remove();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
    }

    return <div className="space-y-3">
        <div className="flex justify-end"><button className="btn btn-sm btn-outline" onClick={download}>Export statistics CSV</button></div>
        <div className="overflow-x-auto">
            <svg viewBox={"0 0 " + width + " " + height} style={{width: "100%", minWidth: width}} role="img" aria-label="Volume weighted circumferential dose box plots with whole skin reference">
                {Array.from({ length: 6 }, (_, index) => {
                    const value = min + (max - min) * index / 5;
                    return <g key={index}>
                        <line x1={left} x2={width-right} y1={y(value)} y2={y(value)} stroke="currentColor" opacity=".14"/>
                        <text x={left-8} y={y(value)+4} textAnchor="end" fill="currentColor" fontSize="11">{format(value)}</text>
                    </g>;
                })}
                {unit === "%" && <line x1={left} x2={width-right} y1={y(100)} y2={y(100)} stroke="currentColor" strokeDasharray="5 4" opacity=".55"/>}
                <line x1={x(rows.length-1)-slot*.8} x2={x(rows.length-1)-slot*.8} y1={top} y2={height-bottom} stroke="currentColor" opacity=".25"/>
                {rows.map((row, i) => {
                    const s = row.stats, cx = x(i), half = Math.min(7, slot*.34);
                    const whole = i === rows.length - 1;
                    const color = whole ? "var(--dose-plot-reference, #657280)" : "var(--dose-plot-accent, #527c9c)";
                    const label = whole ? "Whole" : row.label + "°";
                    return <g key={row.label}>
                        <title>{s ? label + ": median " + format(s.median) + " " + unit + "; P05–P95 " + format(s.p05) + "–" + format(s.p95) + "; volume " + format(s.volume/1000) + " cm³" : label + ": no samples"}</title>
                        {s ? <>
                            <line x1={cx} x2={cx} y1={y(s.p05)} y2={y(s.p95)} stroke={color}/>
                            <line x1={cx-half/2} x2={cx+half/2} y1={y(s.p05)} y2={y(s.p05)} stroke={color}/>
                            <line x1={cx-half/2} x2={cx+half/2} y1={y(s.p95)} y2={y(s.p95)} stroke={color}/>
                            <rect x={cx-half} y={y(s.q3)} width={2*half} height={Math.max(1,y(s.q1)-y(s.q3))} fill={color} fillOpacity=".2" stroke={color}/>
                            <line x1={cx-half} x2={cx+half} y1={y(s.median)} y2={y(s.median)} stroke={color} strokeWidth="2"/>
                        </> : <text x={cx} y={height-bottom-5} fill="currentColor" opacity=".5" textAnchor="middle">–</text>}
                        {(whole || Number(row.label)%30===0) && <text x={cx} y={height-bottom+18} fontSize="11" fill="currentColor" textAnchor="middle">{label}</text>}
                    </g>;
                })}
                <text x="17" y={height/2} transform={"rotate(-90 17 "+height/2+")"} textAnchor="middle" fill="currentColor" fontSize="12">Dose [{unit}]</text>
                <text x={width/2} y={height-8} textAnchor="middle" fill="currentColor" fontSize="12">Anatomical angle [degrees] · {step}° strips</text>
            </svg>
        </div>
        <details>
            <summary className="cursor-pointer text-sm">Dose statistics</summary>
            <div className="overflow-x-auto">
                <table className="table table-sm">
                    <thead><tr>{["Strip", "Samples", "Volume [cm³]", ...columns.slice(2).map(key => key + " [" + unit + "]")].map(label => <th key={label}>{label}</th>)}</tr></thead>
                    <tbody>{rows.map(row => <tr key={row.label}><td>{row.label === "Whole" ? "Whole" : row.label+"°"}</td>
                        {columns.map(key => <td key={key}>{row.stats ? format(key==="volume" ? row.stats[key]/1000 : row.stats[key]) : "—"}</td>)}
                    </tr>)}</tbody>
                </table>
            </div>
        </details>
    </div>;
}
