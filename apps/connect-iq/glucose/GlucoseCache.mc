import Toybox.Lang;

(:background)
function receivedGlucose(previous as Dictionary?, code as Number, data, now as Number) as Dictionary {
    if (code == 200 && data instanceof Dictionary) {
        var observed = data["observed"];
        if ("available".equals(data["source"]) && observed instanceof Number && observed > 0 && observed <= now) {
            return {"source"=>"available", "observed"=>data["observed"], "mgdl"=>data["mgdl"], "limit"=>data["limit"],
                "trend"=>data["trend"], "arrows"=>data["arrows"], "fetched"=>now};
        }
        return {"source"=>"missing"};
    }
    if (code == 401 || code == 403 || code == 200) { return {"source"=>"missing"}; }
    if (previous != null) { previous["offline"] = true; return previous; }
    return {"offline"=>true};
}
