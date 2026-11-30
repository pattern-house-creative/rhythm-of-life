import Toybox.Lang;

(:glance, :background)
module WristFeature {
    (:live) const NAME = "Glucose Now";
    (:fixture) const NAME = "Glucose DEMO";
    (:live) const SHORT_NAME = "Glucose";
    (:fixture) const SHORT_NAME = "DEMO";
    const PATH = "glucose-now";
    const REFRESH_SECONDS = 300;
    const MIN_REQUEST_SECONDS = 300;
}

(:glance, :background)
module SummaryCache {
    function receive(previous as Dictionary?, code as Number, data, now as Number) as Dictionary {
        if (code == 401 || code == 403) { return {"setup"=>true}; }
        if (code == 502) { return {"source"=>"missing"}; } // malformed upstream read
        var record = receivedGlucose(previous, code, data, now);
        if (code != 200 || !(data instanceof Dictionary) || !"available".equals(record["source"])) {
            return record;
        }
        var value = record["mgdl"], limit = record["limit"];
        if (!(value instanceof Number) || value < 40 || value > 400 ||
                !(limit == null || (value == 40 && "<".equals(limit)) || (value == 400 && ">".equals(limit)))) {
            return {"source"=>"missing"};
        }
        if (limit == null && validChart(data["chart"], record["observed"], value)) {
            record["chart"] = data["chart"];
        }
        return record;
    }

    function validChart(points, observed, value) as Boolean {
        if (!(observed instanceof Number) || !(points instanceof Array) ||
                points.size() < 2 || points.size() > 13) { return false; }
        var last = observed - 3601;
        for (var i = 0; i < points.size(); i++) {
            var point = points[i];
            if (!(point instanceof Array) || point.size() != 2 ||
                    !(point[0] instanceof Number) || point[0] <= last || point[0] > observed ||
                    !(point[1] instanceof Number) || point[1] < 40 || point[1] > 400) { return false; }
            last = point[0];
        }
        var end = points[points.size()-1] as Array;
        return last == observed && end[1] == value;
    }
}
