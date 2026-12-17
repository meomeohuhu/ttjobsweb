package com.ttjobs.backend.repository;

import com.ttjobs.backend.entity.AiMatchEvent;
import java.util.List;
import org.springframework.data.domain.Pageable;
import org.springframework.data.jpa.repository.JpaRepository;
import org.springframework.data.jpa.repository.JpaSpecificationExecutor;
import org.springframework.data.jpa.repository.Query;

public interface AiMatchEventRepository extends JpaRepository<AiMatchEvent, Long>, JpaSpecificationExecutor<AiMatchEvent> {

    List<AiMatchEvent> findAllByOrderByCreatedAtDesc(Pageable pageable);

    long countByEventType(String eventType);

    @Query("select e.eventType, count(e) from AiMatchEvent e group by e.eventType")
    List<Object[]> countByEventTypeGroup();

    @Query("select e.predictedLabel, count(e) from AiMatchEvent e where e.predictedLabel is not null group by e.predictedLabel")
    List<Object[]> countByPredictedLabelGroup();

    @Query(value = """
            select coalesce(j.category, 'UNKNOWN') as category, count(*) as total
            from ai_match_events e
            left join jobs j on j.id = e.job_id
            where e.predicted_label = 'match'
            group by coalesce(j.category, 'UNKNOWN')
            order by total desc
            limit 8
            """, nativeQuery = true)
    List<Object[]> topMatchedIndustries();
}
