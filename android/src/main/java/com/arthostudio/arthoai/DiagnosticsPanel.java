package com.arthostudio.arthoai;

import android.graphics.Canvas;
import android.graphics.Paint;
import android.os.SystemClock;
import android.view.Gravity;
import android.view.View;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;
import java.util.ArrayDeque;
import java.util.Locale;
import org.json.JSONArray;
import org.json.JSONObject;
import static com.arthostudio.arthoai.MainActivity.*;

final class DiagnosticsPanel extends LinearLayout {
    private static final Locale BR = new Locale("pt", "BR");
    private static final int BLUE = 0xffa5d6ff, VIOLET = 0xffc4adff;
    private final MainActivity owner;
    private final TextView advice, elapsed, processor, memory, graphics, traffic, storage, activity, cpuApps, ramApps;
    private final Meter cpu, ram, gpu;
    private final LinearLayout details, meters;
    private final Button expand;
    private long stamp;

    DiagnosticsPanel(MainActivity owner) {
        super(owner);
        this.owner = owner;
        setOrientation(VERTICAL);
        TextView heading = owner.label("Diagnóstico do PC", 21, INK, "sans-serif-medium");
        if (android.os.Build.VERSION.SDK_INT >= 28) heading.setAccessibilityHeading(true);
        addView(heading);
        elapsed = owner.label("", 13, MUTED, "sans-serif");
        addView(elapsed, owner.spaced(3));
        meters = new LinearLayout(owner);
        addView(meters, owner.spaced(12));
        cpu = new Meter("CPU", BLUE);
        ram = new Meter("RAM", ACCENT);
        gpu = new Meter("GPU", VIOLET);
        advice = owner.label("", 14, ACCENT, "sans-serif-medium");
        addView(advice, owner.spaced(9));
        expand = owner.button("", false);
        expand.setOnClickListener(v -> expanded(!detailsVisible()));
        addView(expand, owner.spaced(10));
        details = owner.column();
        addView(details);
        LinearLayout hardware = section("Hardware");
        processor = line(hardware, "Processador", BLUE);
        memory = line(hardware, "Memória", ACCENT);
        graphics = line(hardware, "Placa de vídeo", VIOLET);
        LinearLayout resources = section("Transferências");
        traffic = line(resources, "Rede", 0xffffca86);
        storage = line(resources, "Unidades e espaço livre", ACCENT);
        activity = line(resources, "Atividade dos discos", BLUE);
        LinearLayout apps = section("Maior consumo");
        cpuApps = line(apps, "Por CPU", BLUE);
        ramApps = line(apps, "Por memória", ACCENT);
        expanded(false);
        setVisibility(GONE);
    }

    private boolean detailsVisible() { return details.getVisibility() == VISIBLE; }
    private void expanded(boolean value) {
        details.setVisibility(value ? VISIBLE : GONE);
        expand.setText(value ? "Recolher diagnóstico  ↑" : "Ver diagnóstico completo  ↓");
    }

    private LinearLayout section(String title) {
        LinearLayout box = owner.card();
        box.addView(owner.label(title, 18, INK, "sans-serif-medium"));
        details.addView(box, owner.spaced(10));
        return box;
    }

    private TextView line(LinearLayout box, String caption, int tint) {
        box.addView(owner.label(caption, 13, tint, "sans-serif-medium"), owner.spaced(13));
        TextView value = owner.label("—", 14, INK, "sans-serif");
        box.addView(value, owner.spaced(3));
        return value;
    }

    void pause() { setVisibility(GONE); }

    void reset() {
        setVisibility(GONE);
        expanded(false);
        stamp = 0;
        cpu.graph.clear();
        ram.graph.clear();
        gpu.graph.clear();
    }

    void render(JSONObject data) {
        setVisibility(VISIBLE);
        JSONObject live = data.optJSONObject("diagnostics");
        long minutes = live == null ? data.optLong("uptimeHours", -1) * 60 : live.optLong("uptimeMinutes", -1);
        String time = minutes < 0 ? "Tempo ligado indisponível" : "Ligado há " +
                (minutes >= 1440 ? minutes / 1440 + " d " : "") + (minutes / 60 % 24) + " h" +
                (live == null ? "" : " " + minutes % 60 + " min");
        double total = data.optDouble("totalMemoryGb"), used = data.optDouble("memoryInUseGb");
        String ramLabel = total > 0 && used >= 0 ? gb(used) + " de " + gb(total) : "RAM indisponível";
        int threads = data.optInt("processorCount");
        meters.setVisibility(live == null ? GONE : VISIBLE);
        expand.setVisibility(live == null ? GONE : VISIBLE);
        if (live == null) {
            expanded(false);
            elapsed.setText(time + "  ·  " + threads + " lógicos\n" + ramLabel + (data.has("networkAvailable") ? (data.optBoolean("networkAvailable") ? "  ·  Rede ativa" : "  ·  Sem rede") : ""));
            advice.setTextColor(MUTED);
            advice.setText(data.has("diagnostics") ? "Aguardando a próxima leitura…" :
                    "Atualize o Artho AI no Windows para ver o diagnóstico completo.");
            return;
        }
        long next = live.optLong("stamp");
        boolean fresh = next != stamp;
        stamp = next;
        elapsed.setText(time + "  ·  " + live.optInt("processes") + " processos\nAtividade nos últimos 60 s");
        JSONObject card = live.optJSONObject("gpu");
        JSONObject net = live.optJSONObject("traffic");
        double load = live.optDouble("processorLoad");
        cpu.update(load, fresh);
        ram.update(total > 0 ? 100 * used / total : Double.NaN, fresh);
        gpu.update(card == null ? Double.NaN : card.optDouble("load"), fresh);
        JSONArray alerts = live.optJSONArray("alerts");
        boolean warn = alerts != null && alerts.length() > 0;
        advice.setTextColor(warn ? 0xffffc0aa : ACCENT);
        StringBuilder message = new StringBuilder();
        if (warn) for (int i = 0; i < alerts.length(); i++) {
            if (i != 0) message.append('\n');
            message.append(alerts.optString(i));
        }
        advice.setText(warn ? message.toString() : Double.isNaN(load) ? "Coletando amostras…" : "Sem alertas de uso");
        processor.setText(live.optString("processorName", "CPU") + "  ·  " + threads + " lógicos"
                + (live.optInt("processorGroups") > 1 ? "  ·  grupo atual" : ""));
        memory.setText(ramLabel);
        String video = card == null ? "Indisponível" : card.optString("name", "GPU");
        if (card != null && !card.isNull("temperature")) video += "  ·  " + card.optInt("temperature") + " °C";
        if (card != null && !card.isNull("totalGb")) video += "\nVRAM   " + gb(card.optDouble("usedGb")) + " de " + gb(card.optDouble("totalGb"));
        graphics.setText(video);
        traffic.setText(live.optString("network", "—") + "\n↓  " + rate(net, "received") + "     ↑  " + rate(net, "sent"));
        activity.setText("Leitura   " + rate(live, "read") + "\nGravação   " + rate(live, "write"));
        JSONArray volumes = live.optJSONArray("drives");
        StringBuilder list = new StringBuilder();
        if (volumes != null) for (int i = 0; i < volumes.length(); i++) {
            JSONObject d = volumes.optJSONObject(i);
            if (d == null) continue;
            if (list.length() != 0) list.append('\n');
            list.append(d.optString("volume")).append("   ").append(gb(d.optDouble("free") / 1073741824d))
                .append(" de ").append(gb(d.optDouble("total") / 1073741824d));
        }
        storage.setText(list.length() == 0 ? "Indisponível" : list.toString());
        cpuApps.setText(leaders(live.optJSONArray("topCpu"), true));
        ramApps.setText(leaders(live.optJSONArray("topMemory"), false));
    }

    private static String gb(double n) { return String.format(BR, "%.1f GB", n); }
    private static String rate(JSONObject source, String key) {
        if (source == null || source.isNull(key)) return "—";
        double n = source.optDouble(key);
        return n >= 1000000 ? String.format(BR, "%.1f MB/s", n / 1000000) : String.format(BR, "%.1f KB/s", n / 1000);
    }

    private static String leaders(JSONArray list, boolean cpu) {
        StringBuilder text = new StringBuilder();
        if (list != null) for (int i = 0; i < list.length(); i++) {
            JSONObject app = list.optJSONObject(i);
            if (app == null) continue;
            if (text.length() > 0) text.append('\n');
            text.append(app.optString("name")).append("   ·   ").append(cpu
                    ? String.format(BR, "%.0f%%", app.optDouble("cpu"))
                    : String.format(BR, "%.1f MB", app.optDouble("memory") / 1048576));
        }
        return text.length() == 0 ? "Aguardando leituras" : text.toString();
    }

    private final class Meter {
        final TextView value;
        final Chart graph;
        Meter(String title, int color) {
            LinearLayout panel = owner.column();
            panel.setBackground(owner.surface(SURFACE, 16, BORDER));
            panel.setPadding(owner.dp(10), owner.dp(12), owner.dp(10), owner.dp(10));
            panel.setGravity(Gravity.CENTER_HORIZONTAL);
            panel.addView(owner.label(title, 12, color, "sans-serif-medium"));
            value = owner.label("—", 22, INK, "sans-serif-medium");
            panel.addView(value);
            graph = new Chart(owner, color);
            panel.addView(graph, new LayoutParams(-1, owner.dp(36)));
            LayoutParams space = new LayoutParams(0, -1, 1);
            if (meters.getChildCount() > 0) space.leftMargin = owner.dp(7);
            meters.addView(panel, space);
        }
        void update(double n, boolean fresh) {
            value.setText(Double.isFinite(n) ? Math.round(n) + "%" : "—");
            if (fresh) graph.add((float)n);
        }
    }

    private static final class Chart extends View {
        private final ArrayDeque<float[]> points = new ArrayDeque<>();
        private final Paint line = new Paint(Paint.ANTI_ALIAS_FLAG);
        private long last;
        Chart(MainActivity owner, int color) {
            super(owner);
            line.setStrokeWidth(owner.dp(2));
            line.setColor(color);
            line.setStrokeCap(Paint.Cap.ROUND);
        }
        void clear() { points.clear(); invalidate(); }
        void add(float value) {
            long now = SystemClock.elapsedRealtime();
            if (now - last > 6500) points.clear();
            float delta = now - last;
            last = now;
            for (float[] point : points) point[0] += delta;
            while (!points.isEmpty() && points.peek()[0] > 60000) points.remove();
            points.add(new float[]{0, value});
            invalidate();
        }
        @Override protected void onDraw(Canvas canvas) {
            float pad = line.getStrokeWidth();
            float w = getWidth() - pad * 2, h = getHeight() - pad * 2;
            line.setAlpha(35);
            for (int i = 0; i <= 2; i++) canvas.drawLine(pad, pad + i*h/2, pad+w, pad + i*h/2, line);
            line.setAlpha(255);
            float lastX = 0, lastY = Float.NaN;
            for (float[] point : points) {
                float x = pad + w * (1 - point[0] / 60000);
                float y = pad + h * (1 - point[1] / 100);
                if (Float.isFinite(lastY) && Float.isFinite(y)) canvas.drawLine(lastX, lastY, x, y, line);
                lastX = x;
                lastY = y;
            }
            if (Float.isFinite(lastY)) canvas.drawCircle(lastX, lastY, pad, line);
        }
    }
}
