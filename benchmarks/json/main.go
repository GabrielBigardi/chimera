package main

import (
	"encoding/json"
	"fmt"
	"strconv"
)

type record struct {
	ID    int      `json:"id"`
	Name  string   `json:"name"`
	Score float64  `json:"score"`
	Tags  []string `json:"tags"`
}

type dataset struct {
	Records []record `json:"records"`
}

func main() {
	records := make([]record, 0)
	for id := 0; id < 100000; id++ {
		records = append(records, record{id, "record " + strconv.Itoa(id), float64(id) / 4.0, []string{"a", "b" + strconv.Itoa(id%7)}})
	}
	text, _ := json.Marshal(dataset{records})
	var back dataset
	if err := json.Unmarshal(text, &back); err != nil {
		panic(err)
	}
	total := 0
	for _, r := range back.Records {
		total += r.ID + len(r.Tags)
	}
	fmt.Printf("%d records, checksum %d\n", len(back.Records), total)
}
