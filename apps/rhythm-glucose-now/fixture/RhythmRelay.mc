import Toybox.Lang;
import Toybox.Time;

// Simulator-only transport. The fixture manifest has its own application ID.
(:background)
module RhythmRelay {
    var calls = 0;
    var replyCode = 200;
    var defer = false;
    function configured() as Boolean { return true; }
    function packet(now as Number) as Dictionary {
        var at = now - 180;
        return {"source"=>"available", "observed"=>at, "mgdl"=>137, "trend"=>"up", "arrows"=>1,
            "chart"=>[[at-3600,118],[at-3300,113],[at-3000,110],[at-2700,112],[at-2400,116],
                [at-2100,118],[at-1800,115],[at-1200,114],[at-900,123],[at-600,127],[at-300,131],[at,137]]};
    }
    function fetchPath(path as String, callback as Method) as Void {
        if (!path.equals("glucose-now")) { throw new Lang.Exception(); }
        calls++;
        if (!defer) { callback.invoke(replyCode, replyCode == 200 ? packet(Time.now().value()) : null); }
    }
}
