import Toybox.Lang;

// Only the simulator sample build includes this module. The clock's minute selects a fictional frame.
(:sample)
module Sample {
    function record(now as Number, minute as Number) as Dictionary? {
        var frame = minute % 8;
        if (frame == 7) {
            return null;
        }
        var record = {
            "mgdl" => 128, "observed" => now - 240, "fetched" => now - 60,
            "source" => "available", "sample" => true, "trend" => "up", "arrows" => 1
        };
        if (frame == 1) {
            record["mgdl"] = 54;
            record["trend"] = "down";
            record["arrows"] = 3;
        } else if (frame == 2) {
            record["mgdl"] = 288;
            record["arrows"] = 0;
        } else if (frame == 3) {
            record["mgdl"] = 400;
            record["limit"] = ">";
        } else if (frame == 4) {
            record["observed"] = now - 25 * 60;
        } else if (frame == 5) {
            record["observed"] = now - 3 * 3600;
        } else if (frame == 6) {
            record["observed"] = now - 17 * 60;
            record["fetched"] = now - 16 * 60;
        }
        return record;
    }
}
